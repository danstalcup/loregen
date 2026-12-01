using System;
using System.Collections.Generic;
using System.Linq;

using LoreGen.Randomizer;
using LoreGen.Terrains;
using LoreGen.WorldGen;

namespace LoreGen.Flora
{
    /// <summary>
    /// Builds a continent's flora (see <see cref="World.FloraOf"/>), shaped by the habitats the continent actually has:
    ///
    /// 1. Survey habitats: the distinct climate and terrain type pairs among the continent's 100 km land blocks (those of
    ///    its subregions, which are worked out if need be), with their area and mean climate.
    /// 2. Decide how many genera: GeneraPerHabitat per habitat, between GeneraMin and GeneraMax (IslandGeneraMin for small
    ///    continents).
    /// 3. Share them among flora types by the habitat area that requires or favours each, with each type's MinGenera.
    /// 4. Place each genus' climate envelope at a real habitat, weighted by area; give it species, each shifted a little.
    /// 5. Give each species a Range (from its type's default shares, tilted per genus) and home areas where it fits best.
    /// 6. Fill gaps: every habitat gets, for each flora type its terrain requires, a species that grows there.
    /// 7. Group genera into families, and name everything.
    ///
    /// Everything depends only on the world seed and the continent.
    /// </summary>
    internal sealed class FloraGenerator
    {
        private sealed class Habitat
        {
            public Climate Climate;
            public TerrainType TerrainType;
            public TerrainFloraRule Rule;
            public int Blocks;
            public double T, M, E;
        }

        // A subregion (or a region, in worlds without subregions) with its mean climate
        private sealed class Area
        {
            public Region Region;
            public Subregion Subregion;
            public double T, M, E;
        }

        private readonly World world;
        private readonly Continent continent;
        private readonly FloraData data;
        private readonly FloraRules rules;
        private readonly ContinentFlora flora;
        private readonly Rnd rnd;
        private readonly List<Habitat> habitats = new List<Habitat>();
        private readonly List<Area> areas = new List<Area>();
        private readonly Dictionary<FloraGenus, double> tilts = new Dictionary<FloraGenus, double>();
        private int landBlocks;

        private FloraGenerator(World world, Continent continent, FloraData data, int seed)
        {
            this.world = world;
            this.continent = continent;
            this.data = data;
            rules = data.Rules;
            flora = new ContinentFlora(world, continent, data, seed);
            rnd = new Rnd(seed);
        }

        public static ContinentFlora Build(World world, Continent continent, FloraData data, int seed)
        {
            var generator = new FloraGenerator(world, continent, data, seed);
            generator.Run();
            return generator.flora;
        }

        private void Run()
        {
            SurveyHabitats();
            if (habitats.Count == 0) return;

            int count = (int)Math.Round(rules.GeneraPerHabitat * habitats.Count);
            int min = landBlocks < rules.SmallContinentBlocks ? rules.IslandGeneraMin : rules.GeneraMin;
            count = Math.Max(min, Math.Min(rules.GeneraMax, count));

            foreach (FloraType type in AllocateTypes(count))
                AddGenus(type, PickHabitat(type));
            foreach (FloraGenus genus in flora.genera.ToList()) AddSpecies(genus);
            FillGaps();
            GroupFamilies();
            Name();
            for (int i = 0; i < flora.species.Count; i++) flora.species[i].Index = i;
        }

        // ---- 1. Habitats ------------------------------------------------------------------------------

        private void SurveyHabitats()
        {
            var byKey = new Dictionary<(int, int), Habitat>();
            foreach (Region region in continent.Regions)
            {
                var groups = new List<(Subregion Subregion, IEnumerable<WorldBlock> Blocks)>();
                if (world.HasSubregions)
                    foreach (Subregion sub in world.SubregionsOf(region)) groups.Add((sub, sub.Blocks));
                else
                    groups.Add((null, region.RegionArea.Blocks()));

                foreach (var group in groups)
                {
                    double t = 0, m = 0, e = 0;
                    int n = 0, withElevation = 0;
                    foreach (WorldBlock block in group.Blocks)
                    {
                        WorldBlockStatus s = block.Status;
                        if (s.WaterStatus == WorldBlockWaterStatus.Water || s.Terrain == null) continue;
                        TerrainFloraRule rule = data.RuleFor(s.Terrain.TerrainType);
                        var climate = ContinentFlora.ClimateOf(block);
                        n++;
                        t += climate.Temperature;
                        m += climate.Moisture;
                        if (climate.Elevation.HasValue) { e += climate.Elevation.Value; withElevation++; }
                        if (rule == null) continue;
                        var key = (s.Terrain.Climate.ID, s.Terrain.TerrainType.ID);
                        if (!byKey.TryGetValue(key, out Habitat h))
                            byKey[key] = h = new Habitat { Climate = s.Terrain.Climate, TerrainType = s.Terrain.TerrainType, Rule = rule };
                        h.Blocks++;
                        h.T += climate.Temperature;
                        h.M += climate.Moisture;
                        h.E += climate.Elevation ?? 0;
                    }
                    if (n == 0) continue;
                    landBlocks += n;
                    areas.Add(new Area { Region = region, Subregion = group.Subregion, T = t / n, M = m / n, E = withElevation > 0 ? e / withElevation : 0 });
                }
            }
            foreach (Habitat h in byKey.Values.OrderBy(h => h.Climate.ID).ThenBy(h => h.TerrainType.ID))
            {
                h.T /= h.Blocks; h.M /= h.Blocks; h.E /= h.Blocks;
                habitats.Add(h);
            }
        }

        // How much a habitat wants genera of a type
        private static double Suitability(Habitat h, FloraType type)
        {
            TerrainFloraRule rule = h.Rule;
            if (!rule.Allows(type)) return 0;
            if (type == FloraType.Aquatic && !rule.CoverTargets.ContainsKey(FloraLayer.Water)) return 0;
            if (type == FloraType.Vine && !rule.CoverTargets.ContainsKey(FloraLayer.Canopy) && !rule.CoverTargets.ContainsKey(FloraLayer.Shrub)) return 0;
            if (rule.Requires.Any(group => group.Contains(type))) return 3;
            if (rule.Favoured.Contains(type)) return 1.5;
            if (rule.Disfavoured.Contains(type)) return 0.3;
            return 0.6;
        }

        // ---- 2-3. How many genera of each type -----------------------------------------------------------

        private List<FloraType> AllocateTypes(int count)
        {
            var types = Enum.GetValues(typeof(FloraType)).Cast<FloraType>().ToList();
            var weight = types.ToDictionary(t => t, t => habitats.Sum(h => h.Blocks * Suitability(h, t)));
            var allocation = types.ToDictionary(t => t, t => 0);
            foreach (FloraType t in types)
            {
                bool wanted = habitats.Any(h => h.Rule.Allows(t) && (h.Rule.Requires.Any(g => g.Contains(t)) || h.Rule.Favoured.Contains(t)));
                if (wanted && weight[t] > 0) allocation[t] = data.Types[t].MinGenera;
            }
            int remaining = count - allocation.Values.Sum();
            double total = weight.Values.Sum();
            if (remaining > 0 && total > 0)
            {
                // Largest remainder, so the shares add up exactly
                var exact = types.ToDictionary(t => t, t => remaining * weight[t] / total);
                foreach (FloraType t in types) allocation[t] += (int)Math.Floor(exact[t]);
                int left = count - allocation.Values.Sum();
                foreach (FloraType t in types.OrderByDescending(t => exact[t] - Math.Floor(exact[t])).ThenBy(t => t).Take(left))
                    allocation[t]++;
            }
            return types.SelectMany(t => Enumerable.Repeat(t, allocation[t])).ToList();
        }

        private Habitat PickHabitat(FloraType type)
        {
            double total = habitats.Sum(h => h.Blocks * Suitability(h, type));
            if (total <= 0) return habitats[rnd.Unweighted(habitats.Count)];
            double roll = rnd.R01() * total;
            foreach (Habitat h in habitats)
            {
                roll -= h.Blocks * Suitability(h, type);
                if (roll < 0) return h;
            }
            return habitats[habitats.Count - 1];
        }

        // ---- 4. Genera and species --------------------------------------------------------------------

        private FloraGenus AddGenus(FloraType type, Habitat h)
        {
            var genus = new FloraGenus
            {
                Type = type,
                Seed = ContinentFlora.Mix(flora.Seed, 0x100, flora.genera.Count),
                OptimumTemperature = Clamp01(h.T + rnd.Normal(0, rules.OptimumJitter)),
                OptimumMoisture = Clamp01(h.M + rnd.Normal(0, rules.OptimumJitter)),
                TemperatureTolerance = rnd.Unweighted(rules.ToleranceMin, rules.ToleranceMax),
                MoistureTolerance = rnd.Unweighted(rules.ToleranceMin, rules.ToleranceMax),
                TopAbundance = rnd.Unweighted(rules.GenusAbundanceMin, rules.GenusAbundanceMax),
                Size = PickSize(type)
            };
            // Succulents keep to dry ground, ferns and water plants to damp
            if (type == FloraType.Succulent) genus.OptimumMoisture = Math.Min(genus.OptimumMoisture, 0.4);
            if (type == FloraType.Fern || type == FloraType.Aquatic) genus.OptimumMoisture = Math.Max(genus.OptimumMoisture, 0.45);
            if (type == FloraType.Tree) genus.MaxElevation = Math.Min(1, Math.Max(0, h.E) + rnd.Unweighted(0.15, 0.45));
            tilts[genus] = rnd.Unweighted(-rules.GenusRangeSpread, rules.GenusRangeSpread);
            flora.genera.Add(genus);
            return genus;
        }

        private SizeClass PickSize(FloraType type)
        {
            double roll = rnd.R01();
            switch (type)
            {
                case FloraType.Tree: return roll < 0.2 ? SizeClass.Small : roll < 0.7 ? SizeClass.Medium : SizeClass.Large;
                case FloraType.Succulent: return roll < 0.6 ? SizeClass.Small : roll < 0.9 ? SizeClass.Medium : SizeClass.Large;
                default: return roll < 0.3 ? SizeClass.Small : roll < 0.8 ? SizeClass.Medium : SizeClass.Large;
            }
        }

        private void AddSpecies(FloraGenus genus)
        {
            double width = ((genus.TemperatureTolerance + genus.MoistureTolerance) / 2 - rules.ToleranceMin) / Math.Max(1e-9, rules.ToleranceMax - rules.ToleranceMin);
            int max = rules.SpeciesPerGenusMax;
            int count = Math.Max(1, Math.Min(max, (int)Math.Round(rnd.Normal(1 + width * (max - 1) * 0.6, 1.2))));
            double abundance = genus.TopAbundance;
            for (int k = 0; k < count; k++)
            {
                bool first = k == 0;
                var s = NewSpecies(genus,
                    first ? genus.OptimumTemperature : Clamp01(genus.OptimumTemperature + rnd.Unweighted(-0.6, 0.6) * genus.TemperatureTolerance),
                    first ? genus.OptimumMoisture : Clamp01(genus.OptimumMoisture + rnd.Unweighted(-0.6, 0.6) * genus.MoistureTolerance),
                    genus.TemperatureTolerance * (first ? 0.9 : rnd.Unweighted(0.5, 0.9)),
                    genus.MoistureTolerance * (first ? 0.9 : rnd.Unweighted(0.5, 0.9)),
                    abundance);
                if (genus.Type == FloraType.Tree && !first) s.MaxElevation = Math.Min(1, genus.MaxElevation + rnd.Unweighted(-0.05, 0.05));
                AssignRange(s);
                abundance -= rnd.Unweighted(rules.SiblingDropMin, rules.SiblingDropMax);
            }
        }

        private FloraSpecies NewSpecies(FloraGenus genus, double t, double m, double tolT, double tolM, double abundance)
        {
            var s = new FloraSpecies
            {
                Genus = genus,
                Seed = ContinentFlora.Mix(genus.Seed, 0x200, genus.species.Count),
                OptimumTemperature = t,
                OptimumMoisture = m,
                TemperatureTolerance = tolT,
                MoistureTolerance = tolM,
                MaxElevation = genus.MaxElevation,
                BaseAbundance = abundance
            };
            genus.species.Add(s);
            flora.species.Add(s);
            return s;
        }

        // ---- 5. Range ---------------------------------------------------------------------------------

        private void AssignRange(FloraSpecies s)
        {
            double[] shares = data.Types[s.Type].RangeShares;
            double tilt = tilts[s.Genus];
            // A positive tilt moves the genus toward widespread, a negative one toward local
            double[] weights = new double[4];
            for (int i = 0; i < 4; i++) weights[i] = shares[i] * Math.Exp(-tilt * (i - 1.5) * 1.5);
            double roll = rnd.R01() * weights.Sum();
            int kind = 0;
            while (kind < 3 && (roll -= weights[kind]) >= 0) kind++;
            s.Range = (RangeKind)kind;

            // A genus' first ("Common") species is never one of the local ones
            if (s.Genus.species.Count == 1 && s.Range > RangeKind.Regional)
                s.Range = rnd.R01() * (weights[0] + weights[1]) < weights[0] ? RangeKind.Widespread : RangeKind.Regional;

            bool subregions = areas.Any(a => a.Subregion != null);
            if ((s.Range == RangeKind.Local || s.Range == RangeKind.Endemic) && !subregions) s.Range = RangeKind.Regional;

            Func<Area, double> fit = a => s.LooseClimateFit(a.T, a.M, a.E, rules.ClimateFitSteepness);
            switch (s.Range)
            {
                case RangeKind.Regional:
                    {
                        var ranked = areas.GroupBy(a => a.Region).Select(g => (Region: g.Key, Fit: g.Max(fit)))
                            .OrderByDescending(x => x.Fit).ThenBy(x => flora.RegionKey(x.Region)).Select(x => x.Region).ToList();
                        s.HomeRegions = PickHomes(ranked, 1 + rnd.Unweighted(Math.Max(1, rules.RegionalHomesMax))).ToList();
                        break;
                    }
                case RangeKind.Local:
                case RangeKind.Endemic:
                    {
                        var ranked = areas.Where(a => a.Subregion != null).OrderByDescending(fit).ThenBy(a => a.Subregion.Seed).Select(a => a.Subregion).ToList();
                        int count = s.Range == RangeKind.Endemic ? 1 : 1 + rnd.Unweighted(Math.Max(1, rules.LocalHomesMax));
                        s.HomeSubregions = PickHomes(ranked, count).ToList();
                        break;
                    }
            }
        }

        // The best-fitting home, then the rest drawn from the next best few
        private IEnumerable<T> PickHomes<T>(List<T> ranked, int count)
        {
            if (ranked.Count == 0) yield break;
            yield return ranked[0];
            var pool = ranked.Skip(1).Take(Math.Max(5, count * 2)).ToList();
            for (int i = 1; i < count && pool.Count > 0; i++)
            {
                int pick = rnd.Unweighted(pool.Count);
                yield return pool[pick];
                pool.RemoveAt(pick);
            }
        }

        // ---- 6. Gaps ----------------------------------------------------------------------------------

        private void FillGaps()
        {
            foreach (Habitat h in habitats)
            {
                foreach (IReadOnlyList<FloraType> requirement in h.Rule.Requires)
                {
                    bool covered = flora.species.Any(s => requirement.Contains(s.Type) && h.Rule.Allows(s.Type) && s.Range != RangeKind.Endemic
                        && (s.ClimateFit(h.T, h.M, h.E, rules.ClimateFitSteepness) ?? double.NegativeInfinity) >= rules.GapFitMin);
                    if (covered) continue;
                    FloraType type = requirement.FirstOrDefault(t => h.Rule.Allows(t));
                    if (!h.Rule.Allows(type)) continue;
                    FloraGenus genus = flora.genera
                        .Where(g => g.Type == type && g.species.Count < rules.SpeciesPerGenusMax)
                        .OrderBy(g => Math.Abs(g.OptimumTemperature - h.T) + Math.Abs(g.OptimumMoisture - h.M))
                        .FirstOrDefault();
                    if (genus == null || Math.Abs(genus.OptimumTemperature - h.T) > 2 * genus.TemperatureTolerance || Math.Abs(genus.OptimumMoisture - h.M) > 2 * genus.MoistureTolerance)
                        genus = AddGenus(type, h);
                    double abundance = genus.species.Count == 0 ? genus.TopAbundance : genus.TopAbundance - 0.5;
                    var s = NewSpecies(genus, h.T, h.M,
                        Math.Max(rules.ToleranceMin, genus.TemperatureTolerance * 0.8),
                        Math.Max(rules.ToleranceMin, genus.MoistureTolerance * 0.8), abundance);
                    s.MaxElevation = Math.Max(s.MaxElevation, Math.Min(1, h.E + 0.15));
                    s.Range = RangeKind.Widespread;
                }
            }
        }

        // ---- 7. Families and names ------------------------------------------------------------------------

        private void GroupFamilies()
        {
            var order = flora.genera.OrderBy(g => g.Type).ThenBy(g => g.Seed).ToList();
            FloraFamily family = null;
            int target = 0;
            foreach (FloraGenus genus in order)
            {
                bool fits = family != null && family.genera.Count < target
                    && family.genera.Select(g => g.Type).Append(genus.Type).Distinct().Count() <= rules.FamilyTypesMax;
                if (!fits)
                {
                    family = new FloraFamily(null);
                    flora.families.Add(family);
                    target = Math.Max(1, Math.Min(rules.FamilyGeneraMax, (int)Math.Round(rnd.Normal(rules.GeneraPerFamily, 1))));
                }
                family.genera.Add(genus);
                genus.Family = family;
            }
        }

        private void Name()
        {
            var namer = new FloraNamer(world, flora);
            flora.Namer = namer;
            foreach (FloraGenus genus in flora.genera) namer.NameGenus(genus);
            foreach (FloraFamily family in flora.families) namer.NameFamily(family);
            foreach (FloraGenus genus in flora.genera)
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int k = 0; k < genus.species.Count; k++) namer.NameSpecies(genus.species[k], k, used);
            }
        }

        private static double Clamp01(double v) { return Math.Max(0, Math.Min(1, v)); }
    }
}
