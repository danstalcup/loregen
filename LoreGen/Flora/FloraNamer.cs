using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using LoreGen.Lang;
using LoreGen.WorldGen;

namespace LoreGen.Flora
{
    /// <summary>
    /// Names a continent's plants. Scholarly names (families, genera, the binomial's epithet) come from the continent's root
    /// language with Latin-style endings, and are the same across the continent. Common names are descriptive ("Pale
    /// Silverbark"): a genus' common name is mostly the same across the continent, but some regions have their own.
    ///
    /// Every name depends only on seeds, never on what was named before, so names do not change with the order things
    /// are looked at.
    /// </summary>
    public sealed class FloraNamer
    {
        private const int MaxAttempts = 20;

        private readonly World world;
        private readonly ContinentFlora flora;
        private readonly FloraNameData names;
        private readonly HashSet<string> genusNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> commonNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<FloraGenus, string> roots = new Dictionary<FloraGenus, string>();
        private readonly Dictionary<(FloraGenus, Region), string> regional = new Dictionary<(FloraGenus, Region), string>();

        internal FloraNamer(World world, ContinentFlora flora)
        {
            this.world = world;
            this.flora = flora;
            names = flora.Data.Names;
        }

        /// <summary>Gives a genus its scholarly and continent-wide common names.</summary>
        internal void NameGenus(FloraGenus genus)
        {
            for (int attempt = 0; attempt < MaxAttempts * 5; attempt++)
            {
                int seed = ContinentFlora.Mix(genus.Seed, 0x31, attempt);
                string root = Root(seed);
                string ending = names.GenusEndings[(int)(ContinentFlora.Unit(seed, 0x32, 0) * names.GenusEndings.Count)];
                string name = Capitalize(root + ending);
                if (genusNames.Add(name) || attempt == MaxAttempts * 5 - 1)
                {
                    genus.Name = name;
                    roots[genus] = root;
                    break;
                }
            }
            genus.CommonName = UniqueCommonName(genus, ContinentFlora.Mix(genus.Seed, 0x33, 0), commonNames);
        }

        /// <summary>Names a family after one of its genera ("Argentis" gives "Argentaceae").</summary>
        internal void NameFamily(FloraFamily family)
        {
            FloraGenus type = family.Genera[0];
            family.Name = Capitalize(roots.TryGetValue(type, out string root) ? root : type.Name.ToLowerInvariant()) + names.FamilySuffix;
        }

        /// <summary>
        /// Gives a species its qualifier and epithet. The first (most abundant) of several siblings is the "Common" one;
        /// the rest are told apart by how their climate differs from their genus' (Marsh, Frost...) or by a plain
        /// descriptor. An endemic species is named after its home region instead.
        /// </summary>
        internal void NameSpecies(FloraSpecies s, int rank, HashSet<string> usedInGenus)
        {
            FloraGenus g = s.Genus;
            if (s.Range == RangeKind.Endemic && s.HomeSubregions.Count > 0)
            {
                Region home = s.HomeSubregions.First().Region;
                string place = PlaceWord(home?.Name);
                if (place != null && usedInGenus.Add("place:" + place))
                {
                    s.Qualifier = place;
                    s.Epithet = LatinStem(place) + "ensis";
                    return;
                }
            }

            var kinds = new List<string>();
            if (rank == 0 && g.species.Count > 1) kinds.Add("First");
            if (rank > 0)
            {
                double dt = s.OptimumTemperature - g.OptimumTemperature, dm = s.OptimumMoisture - g.OptimumMoisture;
                if (Math.Abs(dm) >= Math.Abs(dt) && Math.Abs(dm) > 0.03) kinds.Add(dm > 0 ? "Wet" : "Dry");
                else if (Math.Abs(dt) > 0.03) kinds.Add(dt > 0 ? "Warm" : "Cold");
            }
            kinds.Add("Any");

            foreach (string kind in kinds)
            {
                if (!names.Qualifiers.TryGetValue(kind, out var list)) continue;
                int start = (int)(ContinentFlora.Unit(s.Seed, 0x41, kind.Length) * list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    FloraNameData.Qualifier q = list[(start + i) % list.Count];
                    if (usedInGenus.Add(q.Epithet))
                    {
                        s.Qualifier = g.species.Count > 1 ? q.Common : null;
                        s.Epithet = q.Epithet;
                        return;
                    }
                }
            }
            // Every qualifier is taken: an epithet from the language
            s.Qualifier = g.species.Count > 1 ? "Other" : null;
            s.Epithet = Root(ContinentFlora.Mix(s.Seed, 0x42, 0)) + "ensis";
        }

        /// <summary>A genus' common name in a region: usually its continent-wide one, sometimes the region's own.</summary>
        public string GenusCommonName(FloraGenus genus, Region region)
        {
            if (region == null || ContinentFlora.Unit(genus.Seed, flora.RegionKey(region), 0x51) >= flora.Data.Rules.RegionalNameChance)
                return genus.CommonName;
            lock (regional)
            {
                if (!regional.TryGetValue((genus, region), out string name))
                {
                    name = CommonNameFrom(genus, ContinentFlora.Mix(genus.Seed, flora.RegionKey(region), 0x52));
                    if (string.Equals(name, genus.CommonName, StringComparison.OrdinalIgnoreCase))
                        name = CommonNameFrom(genus, ContinentFlora.Mix(genus.Seed, flora.RegionKey(region), 0x53));
                    regional[(genus, region)] = name;
                }
                return name;
            }
        }

        // ---- Pieces ---------------------------------------------------------------------------------

        private string UniqueCommonName(FloraGenus genus, int seed, HashSet<string> used)
        {
            string name = null;
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                name = CommonNameFrom(genus, ContinentFlora.Mix(seed, attempt, 0x34));
                if (used.Add(name)) return name;
            }
            return name;
        }

        // "Silverbark" or "Velvet Creeper": a descriptor and a noun for the genus' type
        private string CommonNameFrom(FloraGenus genus, int seed)
        {
            IReadOnlyList<string> nouns = names.Nouns[genus.Type];
            string descriptor = names.Descriptors[(int)(ContinentFlora.Unit(seed, 0x35, 0) * names.Descriptors.Count)];
            string noun = nouns[(int)(ContinentFlora.Unit(seed, 0x36, 0) * nouns.Count)];
            if (descriptor.Length + noun.Length <= 10) return descriptor + noun.ToLowerInvariant();
            return descriptor + " " + Capitalize(noun);
        }

        // A word from the continent's language, letters only, without its final vowels, for Latin endings to go on
        private string Root(int seed)
        {
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                string word = world.SimEngine.Language.WordFromSeed(flora.Continent.RootLanguage, new NameContext(NameKind.Plant), ContinentFlora.Mix(seed, attempt, 0x37));
                string stem = LatinStem(word);
                if (stem.Length >= 3 && stem.Length <= 9) return stem;
            }
            return "plant";
        }

        private static string LatinStem(string word)
        {
            var sb = new StringBuilder();
            foreach (char c in (word ?? "").Normalize(NormalizationForm.FormD))
                if (c < 128 && char.IsLetter(c)) sb.Append(char.ToLowerInvariant(c));
            string stem = sb.ToString();
            while (stem.Length > 3 && "aeiouy".IndexOf(stem[stem.Length - 1]) >= 0) stem = stem.Substring(0, stem.Length - 1);
            return stem;
        }

        // The longest word of a place name ("Valdia" from "Northern Valdia"), to name an endemic species after
        private static string PlaceWord(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string word = name.Split(' ').Where(w => w.Length > 0 && !string.Equals(w, "The", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(w => w.Length).FirstOrDefault();
            return string.IsNullOrEmpty(word) || LatinStem(word).Length < 3 ? null : word;
        }

        private static string Capitalize(string s)
        {
            return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
        }
    }
}
