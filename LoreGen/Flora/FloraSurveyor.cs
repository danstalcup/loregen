using System;
using System.Collections.Generic;
using System.Linq;

using LoreGen.Noise;
using LoreGen.Randomizer;
using LoreGen.WorldGen;

namespace LoreGen.Flora
{
    /// <summary>
    /// Surveys a hectare (a 100 m block) for its notable plants (see <see cref="World.SurveyFlora"/>):
    ///
    /// 1. Every species of the continent that can grow there gets its Abundance A (see <see cref="ContinentFlora.AbundanceAt"/>).
    /// 2. A target number of species is drawn from the terrain's richness band, scaled by the climate's plant life, and
    ///    one shift is added to every A so the chances of presence, 10^(A - 6), add up to it (within RichnessShiftClamp).
    /// 3. Each species is present where its own smooth noise field, evened out to run 0 to 1, is below its chance, so
    ///    neighbouring hectares agree and plants grow in stands and patches.
    /// 4. Types the terrain requires are added if missing, vines without anything to climb are dropped, and the list is cut
    ///    to MaxNotableSpecies.
    /// 5. Each layer's cover is drawn from the terrain's targets and shared by weight 10^A; trees and succulents turn
    ///    cover into stems by crown area.
    ///
    /// The survey depends only on the world seed and the hectare, so it is the same every time.
    /// </summary>
    public static class FloraSurveyor
    {
        private static readonly FloraLayer[] LayerOrder = { FloraLayer.Canopy, FloraLayer.Shrub, FloraLayer.Ground, FloraLayer.Surface, FloraLayer.Water, FloraLayer.Host };

        /// <summary>Surveys a 100 m block of a continent's land. An empty survey for water.</summary>
        /// <exception cref="ArgumentException">The block is larger than 100 m</exception>
        public static FloraSurvey Survey(ContinentFlora flora, WorldBlock block)
        {
            if (flora == null) throw new ArgumentNullException("flora");
            if (block == null) throw new ArgumentNullException("block");
            if (!block.IsFinest) throw new ArgumentException("Only 100 m blocks can be surveyed; use ContinentFlora.Characteristic for larger ones.", "block");
            if (!flora.Covers(block)) return new FloraSurvey(block, Array.Empty<FloraSurveyEntry>(), null, 0, 0);

            FloraRules rules = flora.Data.Rules;
            var place = new ContinentFlora.Place(flora, block);
            TerrainFloraRule rule = place.Rule;
            if (rule == null) return new FloraSurvey(block, Array.Empty<FloraSurveyEntry>(), null, 0, 0);
            var rnd = new Rnd(ContinentFlora.Mix(flora.Seed, block.TrueX, ContinentFlora.Mix(block.TrueY, 0x5EED)));

            // 1. Who can grow here
            var eligible = new List<(FloraSpecies Species, double A)>();
            foreach (FloraSpecies s in flora.Species)
            {
                double? a = flora.AbundanceAt(s, place);
                if (a.HasValue) eligible.Add((s, a.Value));
            }

            // 2. How many, and the shift that gets there
            double life = flora.Data.LifeOf(place.Terrain.Climate) switch
            {
                ClimateLife.Sparse => rules.SparseLifeFactor,
                ClimateLife.Dense => rules.DenseLifeFactor,
                _ => 1.0
            };
            int low = Math.Min(rules.MaxNotableSpecies, (int)Math.Round(rule.RichnessMin * life));
            int high = Math.Min(rules.MaxNotableSpecies, Math.Max(low, (int)Math.Round(rule.RichnessMax * life)));
            int target = low + rnd.Unweighted(high - low + 1);
            double shift = target == 0 ? -rules.RichnessShiftClamp : RichnessShift(eligible, target, rules.RichnessShiftClamp);

            // 3. Who is here
            // A is kept without the shift: the shift only sets how many turn up here, not how common each is
            var present = new List<(FloraSpecies Species, double A, bool Required)>();
            if (target > 0)
                foreach (var e in eligible)
                    if (Uniform(flora, e.Species, block) < Math.Min(1, Math.Pow(10, e.A + shift - 6))) present.Add((e.Species, e.A, false));

            // 4. Requirements, hosts and the cap
            foreach (IReadOnlyList<FloraType> requirement in rule.Requires)
            {
                if (present.Any(p => requirement.Contains(p.Species.Type))) continue;
                var pick = eligible.Where(e => requirement.Contains(e.Species.Type)).OrderByDescending(e => e.A).ThenBy(e => e.Species.Index).Select(e => (e.Species, e.A)).FirstOrDefault();
                if (pick.Species == null)
                {
                    // Nothing fits the climate here: the closest fit of the continent's species of that type
                    var fallback = flora.Species.Where(s => requirement.Contains(s.Type) && rule.Allows(s.Type))
                        .OrderByDescending(s => s.BaseAbundance + s.LooseClimateFit(place.Temperature, place.Moisture, place.Elevation, rules.ClimateFitSteepness))
                        .ThenBy(s => s.Index).FirstOrDefault();
                    if (fallback != null) pick = (fallback, Math.Max(0.5, fallback.BaseAbundance - rules.ClimateFitSteepness));
                }
                if (pick.Species != null) present.Add((pick.Species, pick.A, true));
            }
            bool host = present.Any(p => LayerOf(flora, p.Species) == FloraLayer.Canopy || LayerOf(flora, p.Species) == FloraLayer.Shrub);
            if (!host) present.RemoveAll(p => p.Species.Type == FloraType.Vine);
            while (present.Count > rules.MaxNotableSpecies)
            {
                var drop = present.Where(p => !p.Required).OrderBy(p => p.A).ThenByDescending(p => p.Species.Index).FirstOrDefault();
                if (drop.Species == null) break;
                present.Remove(drop);
            }

            // 5. Cover and stems
            double packing = rnd.Unweighted(rules.PackingMin, rules.PackingMax);
            var entries = new List<FloraSurveyEntry>();
            var layerCover = new Dictionary<FloraLayer, double>();
            foreach (FloraLayer layer in LayerOrder.Where(l => l != FloraLayer.Host))
            {
                var here = present.Where(p => LayerOf(flora, p.Species) == layer).OrderBy(p => p.Species.Index).ToList();
                if (here.Count == 0) continue;
                double lowCover = rules.DefaultCoverMin, highCover = rules.DefaultCoverMax;
                if (rule.CoverTargets.TryGetValue(layer, out var targetCover) && targetCover.High > 0) (lowCover, highCover) = targetCover;
                double total = Math.Min(1, Math.Max(rnd.Unweighted(lowCover, highCover), 0.01 * here.Count));
                layerCover[layer] = total;
                Share(flora, here, total, layer, rnd, packing, entries, place.Region, rule);
            }
            var vines = present.Where(p => LayerOf(flora, p.Species) == FloraLayer.Host).OrderBy(p => p.Species.Index).ToList();
            if (vines.Count > 0)
            {
                double hostCover = layerCover.TryGetValue(FloraLayer.Canopy, out double c) ? c : layerCover.TryGetValue(FloraLayer.Shrub, out double sc) ? sc : 0;
                Share(flora, vines, hostCover * rnd.Unweighted(rules.VineCoverMin, rules.VineCoverMax), FloraLayer.Host, rnd, packing, entries, place.Region, rule);
            }

            entries = entries.OrderBy(e => Array.IndexOf(LayerOrder, e.Layer)).ThenByDescending(e => e.Cover).ThenBy(e => e.Species.Index).ToList();
            // Named after the leading plant of the highest layer with real cover ("Silverbark Woodland"), or of the most
            // covered layer where none has much
            FloraLayer? named = LayerOrder.Where(l => l != FloraLayer.Host && layerCover.TryGetValue(l, out double lc) && lc >= LabelCover).Cast<FloraLayer?>().FirstOrDefault()
                ?? layerCover.OrderByDescending(l => l.Value).Select(l => (FloraLayer?)l.Key).FirstOrDefault();
            FloraSurveyEntry lead = entries.FirstOrDefault(e => e.Layer == named);
            string label = lead == null ? null : lead.CommonName + " " + place.Terrain.TerrainType.Name;
            return new FloraSurvey(block, entries, label, target, shift);
        }

        /// <summary>The layer a species grows in.</summary>
        public static FloraLayer LayerOf(ContinentFlora flora, FloraSpecies s)
        {
            return flora.Data.Types[s.Type].Layer;
        }

        // Shares a layer's cover among its species by weight 10^A, jittered, and counts stems where the type is counted. Types
        // the terrain requires get at least RequiredLayerShare of their layer between them (grass is most of a meadow's
        // ground), and every species at least MinCover of the hectare.
        private const double RequiredLayerShare = 0.5;
        private const double LabelCover = 0.2;
        private const double MinCover = 0.01;

        private static void Share(ContinentFlora flora, List<(FloraSpecies Species, double A, bool Required)> here, double total, FloraLayer layer,
            Rnd rnd, double packing, List<FloraSurveyEntry> entries, Region region, TerrainFloraRule rule)
        {
            var weights = here.Select(p => Math.Pow(10, p.A) * rnd.Unweighted(0.5, 1.5)).ToList();
            double sum = weights.Sum();
            double required = here.Select((p, i) => rule.IsRequired(p.Species.Type) ? weights[i] : 0).Sum();
            if (required > 0 && required < sum && required / sum < RequiredLayerShare)
            {
                // Scale the required types' weights up so they hold exactly RequiredLayerShare
                double others = sum - required, scale = RequiredLayerShare * others / ((1 - RequiredLayerShare) * required);
                for (int i = 0; i < here.Count; i++) if (rule.IsRequired(here[i].Species.Type)) weights[i] *= scale;
                sum = weights.Sum();
            }
            var covers = weights.Select(w => Math.Max(MinCover, sum > 0 ? total * w / sum : total / here.Count)).ToList();
            double over = covers.Sum();
            if (over > 1) for (int i = 0; i < covers.Count; i++) covers[i] /= over;
            for (int i = 0; i < here.Count; i++)
            {
                FloraSpecies s = here[i].Species;
                double cover = covers[i];
                FloraTypeInfo info = flora.Data.Types[s.Type];
                int? stems = null;
                if (info.CountMode == CountMode.Count)
                    stems = Math.Max(1, (int)Math.Round(cover * 10000 / info.CrownArea[(int)s.Genus.Size] * packing));
                entries.Add(new FloraSurveyEntry(s, flora.CommonName(s, region), layer, here[i].A, flora.Data.BandName(here[i].A), cover, stems, here[i].Required));
            }
        }

        // The one shift that makes the chances of presence add up to the target, within the clamp
        internal static double RichnessShift(List<(FloraSpecies Species, double A)> eligible, int target, double clamp)
        {
            if (eligible.Count == 0) return 0;
            Func<double, double> expected = s => eligible.Sum(e => Math.Min(1, Math.Pow(10, e.A + s - 6)));
            if (expected(clamp) <= target) return clamp;
            if (expected(-clamp) >= target) return -clamp;
            double lo = -clamp, hi = clamp;
            for (int i = 0; i < 40; i++)
            {
                double mid = (lo + hi) / 2;
                if (expected(mid) < target) lo = mid; else hi = mid;
            }
            return (lo + hi) / 2;
        }

        // ---- Presence noise ----------------------------------------------------------------------------

        // A species' smooth noise at a hectare, evened out to run 0 to 1 (by rank among a sample of the same noise)
        internal static double Uniform(ContinentFlora flora, FloraSpecies s, WorldBlock block)
        {
            FractalNoise noise = flora.NoiseFor(s);
            double scale = flora.Data.Types[s.Type].NoiseScaleMetres / WorldBlock.MetresPerTrueUnit;
            double v = noise.Fbm((block.TrueX + 0.5) / scale, (block.TrueY + 0.5) / scale);
            double[] sample = Calibration.Value;
            int index = Array.BinarySearch(sample, v);
            if (index < 0) index = ~index;
            return (index + 0.5) / (sample.Length + 1);
        }

        internal const int NoiseOctaves = 3;

        private static readonly Lazy<double[]> Calibration = new Lazy<double[]>(() =>
        {
            var noise = new FractalNoise(new SimplexNoise(0x5A3C), NoiseOctaves);
            var rnd = new Random(0x5A3C);
            double[] sample = new double[8192];
            for (int i = 0; i < sample.Length; i++) sample[i] = noise.Fbm(rnd.NextDouble() * 4000, rnd.NextDouble() * 4000);
            Array.Sort(sample);
            return sample;
        });
    }

    /// <summary>The notable plants of one hectare.</summary>
    public sealed class FloraSurvey
    {
        internal FloraSurvey(WorldBlock block, IReadOnlyList<FloraSurveyEntry> entries, string label, int targetSpecies, double richnessShift)
        {
            Block = block;
            Entries = entries;
            Label = label;
            TargetSpecies = targetSpecies;
            RichnessShift = richnessShift;
        }

        /// <summary>The hectare surveyed.</summary>
        public WorldBlock Block { get; }

        /// <summary>Its notable species, by layer (canopy first), then most cover first.</summary>
        public IReadOnlyList<FloraSurveyEntry> Entries { get; }

        /// <summary>A name for it from its leading plant and terrain, for example "Silverbark Woodland", or null if bare.</summary>
        public string Label { get; }

        /// <summary>The number of species the terrain and climate aimed for.</summary>
        public int TargetSpecies { get; }

        /// <summary>The shift added to every species' Abundance to aim for that number.</summary>
        public double RichnessShift { get; }
    }

    /// <summary>One species in a hectare survey.</summary>
    public sealed class FloraSurveyEntry
    {
        internal FloraSurveyEntry(FloraSpecies species, string commonName, FloraLayer layer, double abundance, string band, double cover, int? stems, bool required)
        {
            Species = species;
            CommonName = commonName;
            Layer = layer;
            Abundance = abundance;
            Band = band;
            Cover = cover;
            Stems = stems;
            Required = required;
        }

        /// <summary>The species.</summary>
        public FloraSpecies Species { get; }

        /// <summary>Its common name in the hectare's region.</summary>
        public string CommonName { get; }

        /// <summary>The layer it grows in (Host for vines).</summary>
        public FloraLayer Layer { get; }

        /// <summary>
        /// Its Abundance here (see <see cref="ContinentFlora.AbundanceAt"/>): how common it is in this kind of place, not
        /// counting the hectare's richness shift.
        /// </summary>
        public double Abundance { get; }

        /// <summary>The band its Abundance falls in, or null if below every band.</summary>
        public string Band { get; }

        /// <summary>
        /// How much of the hectare it covers, 0 to 1, within its layer (a vine's is the part of the hectare it covers on
        /// whatever it climbs).
        /// </summary>
        public double Cover { get; }

        /// <summary>Stems in the hectare, for trees and succulents; null for types measured by cover.</summary>
        public int? Stems { get; }

        /// <summary>Whether it was added because the terrain requires its type, rather than turning up by chance.</summary>
        public bool Required { get; }
    }
}
