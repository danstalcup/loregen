using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

using LoreGen.Simulation;

namespace LoreGen.Flora
{
    /// <summary>
    /// What one flora type is like, from "FloraTypes.csv".
    /// </summary>
    public sealed class FloraTypeInfo
    {
        /// <summary>The type.</summary>
        public FloraType Type { get; internal set; }

        /// <summary>Whether it is counted in stems or by cover.</summary>
        public CountMode CountMode { get; internal set; }

        /// <summary>The layer it grows in.</summary>
        public FloraLayer Layer { get; internal set; }

        /// <summary>How big its stands and patches are, in metres: the scale of its presence noise.</summary>
        public double NoiseScaleMetres { get; internal set; }

        /// <summary>Crown area in square metres by <see cref="SizeClass"/>, for types counted in stems.</summary>
        public double[] CrownArea { get; internal set; } = new double[3];

        /// <summary>Genera every continent gets of this type, where its land allows.</summary>
        public int MinGenera { get; internal set; }

        /// <summary>Default shares of each <see cref="RangeKind"/> among its species, summing to 1.</summary>
        public double[] RangeShares { get; internal set; } = new double[4];
    }

    /// <summary>
    /// What one terrain type asks of its flora, from "TerrainFloraRules.csv".
    /// </summary>
    public sealed class TerrainFloraRule
    {
        /// <summary>The terrain type's name, as in TerrainTypes.csv.</summary>
        public string TerrainTypeName { get; internal set; }

        /// <summary>
        /// Flora types that must be present: each entry is one requirement, met by any of the types in it.
        /// </summary>
        public IReadOnlyList<IReadOnlyList<FloraType>> Requires { get; internal set; } = Array.Empty<IReadOnlyList<FloraType>>();

        /// <summary>Types given +1 Abundance here.</summary>
        public IReadOnlyCollection<FloraType> Favoured { get; internal set; } = Array.Empty<FloraType>();

        /// <summary>Types given -1 Abundance here.</summary>
        public IReadOnlyCollection<FloraType> Disfavoured { get; internal set; } = Array.Empty<FloraType>();

        /// <summary>Types that never grow here.</summary>
        public IReadOnlyCollection<FloraType> Excluded { get; internal set; } = Array.Empty<FloraType>();

        /// <summary>Cover range (0 to 1) by layer, for layers the terrain sets a target for.</summary>
        public IReadOnlyDictionary<FloraLayer, (double Low, double High)> CoverTargets { get; internal set; } = new Dictionary<FloraLayer, (double, double)>();

        /// <summary>Fewest notable species in a hectare, before the climate's scaling.</summary>
        public int RichnessMin { get; internal set; }

        /// <summary>Most notable species in a hectare, before the climate's scaling.</summary>
        public int RichnessMax { get; internal set; }

        /// <summary>
        /// The Abundance modifier for a type here: +1 for favoured and required types, -1 for disfavoured ones, otherwise 0
        /// (excluded types are handled separately).
        /// </summary>
        public double Modifier(FloraType type)
        {
            if (Favoured.Contains(type) || IsRequired(type)) return 1;
            if (Disfavoured.Contains(type)) return -1;
            return 0;
        }

        /// <summary>Whether a type meets one of the terrain's requirements.</summary>
        public bool IsRequired(FloraType type)
        {
            return Requires.Any(group => group.Contains(type));
        }

        /// <summary>Whether a type can grow here at all.</summary>
        public bool Allows(FloraType type)
        {
            return !Excluded.Contains(type);
        }
    }

    /// <summary>A named range of Abundance, from "AbundanceBands.csv".</summary>
    public sealed class AbundanceBand
    {
        /// <summary>The band's name, for example "Common".</summary>
        public string Name { get; internal set; }

        /// <summary>The lowest Abundance in the band.</summary>
        public double MinAbundance { get; internal set; }
    }

    /// <summary>
    /// Numbers that shape flora, from "FloraRules.csv" (see that file for what each one means).
    /// </summary>
    public sealed class FloraRules
    {
        public double GeneraPerHabitat;
        public int GeneraMin;
        public int GeneraMax;
        public int SmallContinentBlocks;
        public int IslandGeneraMin;
        public double GeneraPerFamily;
        public int FamilyGeneraMax;
        public int FamilyTypesMax;
        public int SpeciesPerGenusMax;
        public double ToleranceMin;
        public double ToleranceMax;
        public double OptimumJitter;
        public double GenusAbundanceMin;
        public double GenusAbundanceMax;
        public double SiblingDropMin;
        public double SiblingDropMax;
        public double GenusRangeSpread;
        public double ClimateFitSteepness;
        public double GapFitMin;
        public double WidespreadRegionShift;
        public double WidespreadSubregionShift;
        public double RegionalHomeShift;
        public double RegionalSubregionShift;
        public double RegionalAwayShift;
        public double LocalHomeShift;
        public double LocalAwayShift;
        public double EndemicHomeShift;
        public int RegionalHomesMax;
        public int LocalHomesMax;
        public double RichnessShiftClamp;
        public int MaxNotableSpecies;
        public double SparseLifeFactor;
        public double DenseLifeFactor;
        public double DefaultCoverMin;
        public double DefaultCoverMax;
        public double VineCoverMin;
        public double VineCoverMax;
        public double PackingMin;
        public double PackingMax;
        public double RegionalNameChance;
    }

    /// <summary>
    /// Words for plant names, from "FloraNames.csv".
    /// </summary>
    public sealed class FloraNameData
    {
        /// <summary>A qualifier that tells sibling species apart: its common word and its Latin epithet.</summary>
        public sealed class Qualifier
        {
            public string Kind;
            public string Common;
            public string Epithet;
        }

        /// <summary>Base nouns of genus common names, by flora type.</summary>
        public IReadOnlyDictionary<FloraType, IReadOnlyList<string>> Nouns { get; internal set; }

        /// <summary>First parts of genus common names.</summary>
        public IReadOnlyList<string> Descriptors { get; internal set; }

        /// <summary>Qualifiers, by kind (First, Wet, Dry, Cold, Warm, Any).</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<Qualifier>> Qualifiers { get; internal set; }

        /// <summary>Endings for scholarly genus names.</summary>
        public IReadOnlyList<string> GenusEndings { get; internal set; }

        /// <summary>The ending of family names.</summary>
        public string FamilySuffix { get; internal set; }
    }

    /// <summary>
    /// Everything the flora system reads from data files. Loaded with the rest of the engine's data (see
    /// <see cref="SimData.Flora"/>).
    /// </summary>
    public sealed class FloraData
    {
        public const string TypesFile = "FloraTypes.csv";
        public const string TerrainRulesFile = "TerrainFloraRules.csv";
        public const string BandsFile = "AbundanceBands.csv";
        public const string ClimatesFile = "FloraClimates.csv";
        public const string RulesFile = "FloraRules.csv";
        public const string NamesFile = "FloraNames.csv";

        /// <summary>Each flora type, by type.</summary>
        public IReadOnlyDictionary<FloraType, FloraTypeInfo> Types { get; private set; }

        /// <summary>Terrain rules by terrain type name (case does not matter).</summary>
        public IReadOnlyDictionary<string, TerrainFloraRule> TerrainRules { get; private set; }

        /// <summary>Abundance bands, highest first.</summary>
        public IReadOnlyList<AbundanceBand> Bands { get; private set; }

        /// <summary>Plant life by climate name (case does not matter); climates not listed are Moderate.</summary>
        public IReadOnlyDictionary<string, ClimateLife> ClimateLives { get; private set; }

        /// <summary>The numbers that shape flora.</summary>
        public FloraRules Rules { get; private set; }

        /// <summary>Words for plant names.</summary>
        public FloraNameData Names { get; private set; }

        /// <summary>The name of the band an Abundance falls in, or null if it is below every band (absent).</summary>
        public string BandName(double abundance)
        {
            foreach (AbundanceBand band in Bands)
                if (abundance >= band.MinAbundance) return band.Name;
            return null;
        }

        /// <summary>The terrain rule for a terrain type, or null if the type has none.</summary>
        public TerrainFloraRule RuleFor(Terrains.TerrainType type)
        {
            if (type == null) return null;
            TerrainFloraRule rule;
            return TerrainRules.TryGetValue(type.Name, out rule) ? rule : null;
        }

        /// <summary>How much plant life a climate carries.</summary>
        public ClimateLife LifeOf(Terrains.Climate climate)
        {
            ClimateLife life;
            return climate != null && ClimateLives.TryGetValue(climate.Name, out life) ? life : ClimateLife.Moderate;
        }

        /// <summary>
        /// Reads the flora data files through a file reader (normally <see cref="SimData.LoadLines"/>, which looks in the
        /// data folder first and falls back to the embedded copies).
        /// </summary>
        public static FloraData Load(Func<string, string[]> readLines, Func<string, RulesFile> readRules)
        {
            var data = new FloraData();
            data.Types = ParseTypes(readLines(TypesFile));
            data.TerrainRules = ParseTerrainRules(readLines(TerrainRulesFile));
            data.Bands = ParseBands(readLines(BandsFile));
            data.ClimateLives = ParseClimates(readLines(ClimatesFile));
            data.Rules = ParseRules(readRules(RulesFile));
            data.Names = ParseNames(readLines(NamesFile));
            return data;
        }

        // ---- Parsing ----------------------------------------------------------------------------

        private static IEnumerable<string[]> Rows(string[] lines)
        {
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                yield return line.Split(',').Select(s => s.Trim()).ToArray();
            }
        }

        private static double Number(string text, string file)
        {
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new InvalidDataException(file + ": '" + text + "' is not a number");
            return value;
        }

        private static T ParseEnum<T>(string text, string file) where T : struct
        {
            T value;
            if (!Enum.TryParse(text, true, out value) || !Enum.IsDefined(typeof(T), value))
                throw new InvalidDataException(file + ": '" + text + "' is not a " + typeof(T).Name + " (expected one of " + string.Join(", ", Enum.GetNames(typeof(T))) + ")");
            return value;
        }

        private static List<FloraType> TypeList(string text, string file)
        {
            if (string.IsNullOrWhiteSpace(text)) return new List<FloraType>();
            if (string.Equals(text.Trim(), "All", StringComparison.OrdinalIgnoreCase)) return Enum.GetValues(typeof(FloraType)).Cast<FloraType>().ToList();
            return text.Split('|').Select(t => t.Trim()).Where(t => t.Length > 0).Select(t => ParseEnum<FloraType>(t, file)).ToList();
        }

        private static Dictionary<FloraType, FloraTypeInfo> ParseTypes(string[] lines)
        {
            var types = new Dictionary<FloraType, FloraTypeInfo>();
            foreach (string[] row in Rows(lines))
            {
                if (row.Length < 12) throw new InvalidDataException(TypesFile + ": expected 12 columns but found " + row.Length + ": " + string.Join(",", row));
                var info = new FloraTypeInfo
                {
                    Type = ParseEnum<FloraType>(row[0], TypesFile),
                    CountMode = ParseEnum<CountMode>(row[1], TypesFile),
                    Layer = ParseEnum<FloraLayer>(row[2], TypesFile),
                    NoiseScaleMetres = Number(row[3], TypesFile),
                    MinGenera = (int)Number(row[7], TypesFile)
                };
                for (int i = 0; i < 3; i++) info.CrownArea[i] = row[4 + i].Length == 0 ? 0 : Number(row[4 + i], TypesFile);
                if (info.CountMode == CountMode.Count && info.CrownArea.Any(a => a <= 0))
                    throw new InvalidDataException(TypesFile + ": " + info.Type + " is counted in stems, so it needs three crown areas");
                double total = 0;
                for (int i = 0; i < 4; i++) total += info.RangeShares[i] = Number(row[8 + i], TypesFile);
                if (total <= 0) throw new InvalidDataException(TypesFile + ": " + info.Type + " needs some Range share");
                for (int i = 0; i < 4; i++) info.RangeShares[i] /= total;
                if (types.ContainsKey(info.Type)) throw new InvalidDataException(TypesFile + ": " + info.Type + " appears twice");
                types[info.Type] = info;
            }
            foreach (FloraType type in Enum.GetValues(typeof(FloraType)))
                if (!types.ContainsKey(type)) throw new InvalidDataException(TypesFile + ": missing flora type " + type);
            return types;
        }

        private static Dictionary<string, TerrainFloraRule> ParseTerrainRules(string[] lines)
        {
            var rules = new Dictionary<string, TerrainFloraRule>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] row in Rows(lines))
            {
                if (row.Length < 8) throw new InvalidDataException(TerrainRulesFile + ": expected 8 columns but found " + row.Length + ": " + string.Join(",", row));
                var targets = new Dictionary<FloraLayer, (double, double)>();
                foreach (string target in row[5].Split('|').Select(t => t.Trim()).Where(t => t.Length > 0))
                {
                    string[] parts = target.Split(':');
                    string[] range = parts.Length == 2 ? parts[1].Split('-') : null;
                    if (range == null || range.Length != 2) throw new InvalidDataException(TerrainRulesFile + ": a cover target must be Layer:low-high, not '" + target + "'");
                    double low = Number(range[0], TerrainRulesFile) / 100, high = Number(range[1], TerrainRulesFile) / 100;
                    if (low < 0 || high > 1 || low > high) throw new InvalidDataException(TerrainRulesFile + ": cover target '" + target + "' must run from low to high within 0-100");
                    targets[ParseEnum<FloraLayer>(parts[0], TerrainRulesFile)] = (low, high);
                }
                var rule = new TerrainFloraRule
                {
                    TerrainTypeName = row[0],
                    Requires = row[1].Split('|').Select(r => r.Trim()).Where(r => r.Length > 0)
                        .Select(r => (IReadOnlyList<FloraType>)r.Split('/').Select(t => ParseEnum<FloraType>(t.Trim(), TerrainRulesFile)).ToList()).ToList(),
                    Favoured = TypeList(row[2], TerrainRulesFile),
                    Disfavoured = TypeList(row[3], TerrainRulesFile),
                    Excluded = TypeList(row[4], TerrainRulesFile),
                    CoverTargets = targets,
                    RichnessMin = (int)Number(row[6], TerrainRulesFile),
                    RichnessMax = (int)Number(row[7], TerrainRulesFile)
                };
                if (rule.RichnessMin < 0 || rule.RichnessMax < rule.RichnessMin)
                    throw new InvalidDataException(TerrainRulesFile + ": " + rule.TerrainTypeName + " needs 0 <= RichnessMin <= RichnessMax");
                if (rules.ContainsKey(rule.TerrainTypeName)) throw new InvalidDataException(TerrainRulesFile + ": " + rule.TerrainTypeName + " appears twice");
                rules[rule.TerrainTypeName] = rule;
            }
            return rules;
        }

        private static List<AbundanceBand> ParseBands(string[] lines)
        {
            var bands = Rows(lines).Select(row =>
            {
                if (row.Length < 2) throw new InvalidDataException(BandsFile + ": expected Name,MinAbundance but found: " + string.Join(",", row));
                return new AbundanceBand { Name = row[0], MinAbundance = Number(row[1], BandsFile) };
            }).OrderByDescending(b => b.MinAbundance).ToList();
            if (bands.Count == 0) throw new InvalidDataException(BandsFile + ": no bands");
            return bands;
        }

        private static Dictionary<string, ClimateLife> ParseClimates(string[] lines)
        {
            var lives = new Dictionary<string, ClimateLife>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] row in Rows(lines))
            {
                if (row.Length < 2) throw new InvalidDataException(ClimatesFile + ": expected Climate,Life but found: " + string.Join(",", row));
                lives[row[0]] = ParseEnum<ClimateLife>(row[1], ClimatesFile);
            }
            return lives;
        }

        private static FloraRules ParseRules(RulesFile r)
        {
            var rules = new FloraRules
            {
                GeneraPerHabitat = r.D("GeneraPerHabitat"),
                GeneraMin = r.I("GeneraMin"),
                GeneraMax = r.I("GeneraMax"),
                SmallContinentBlocks = r.I("SmallContinentBlocks"),
                IslandGeneraMin = r.I("IslandGeneraMin"),
                GeneraPerFamily = r.D("GeneraPerFamily"),
                FamilyGeneraMax = r.I("FamilyGeneraMax"),
                FamilyTypesMax = r.I("FamilyTypesMax"),
                SpeciesPerGenusMax = r.I("SpeciesPerGenusMax"),
                ToleranceMin = r.D("ToleranceMin"),
                ToleranceMax = r.D("ToleranceMax"),
                OptimumJitter = r.D("OptimumJitter"),
                GenusAbundanceMin = r.D("GenusAbundanceMin"),
                GenusAbundanceMax = r.D("GenusAbundanceMax"),
                SiblingDropMin = r.D("SiblingDropMin"),
                SiblingDropMax = r.D("SiblingDropMax"),
                GenusRangeSpread = r.D("GenusRangeSpread"),
                ClimateFitSteepness = r.D("ClimateFitSteepness"),
                GapFitMin = r.D("GapFitMin"),
                WidespreadRegionShift = r.D("WidespreadRegionShift"),
                WidespreadSubregionShift = r.D("WidespreadSubregionShift"),
                RegionalHomeShift = r.D("RegionalHomeShift"),
                RegionalSubregionShift = r.D("RegionalSubregionShift"),
                RegionalAwayShift = r.D("RegionalAwayShift"),
                LocalHomeShift = r.D("LocalHomeShift"),
                LocalAwayShift = r.D("LocalAwayShift"),
                EndemicHomeShift = r.D("EndemicHomeShift"),
                RegionalHomesMax = r.I("RegionalHomesMax"),
                LocalHomesMax = r.I("LocalHomesMax"),
                RichnessShiftClamp = r.D("RichnessShiftClamp"),
                MaxNotableSpecies = r.I("MaxNotableSpecies"),
                SparseLifeFactor = r.D("SparseLifeFactor"),
                DenseLifeFactor = r.D("DenseLifeFactor"),
                DefaultCoverMin = r.D("DefaultCoverMin") / 100,
                DefaultCoverMax = r.D("DefaultCoverMax") / 100,
                VineCoverMin = r.D("VineCoverMin") / 100,
                VineCoverMax = r.D("VineCoverMax") / 100,
                PackingMin = r.D("PackingMin"),
                PackingMax = r.D("PackingMax"),
                RegionalNameChance = r.D("RegionalNameChance")
            };
            r.Finish();
            if (rules.GeneraMin < 1 || rules.GeneraMax < rules.GeneraMin || rules.IslandGeneraMin < 1)
                throw new InvalidDataException(RulesFile + ": needs 1 <= GeneraMin <= GeneraMax and IslandGeneraMin >= 1");
            if (rules.ToleranceMin <= 0 || rules.ToleranceMax < rules.ToleranceMin)
                throw new InvalidDataException(RulesFile + ": needs 0 < ToleranceMin <= ToleranceMax");
            if (rules.SpeciesPerGenusMax < 1 || rules.MaxNotableSpecies < 1 || rules.FamilyGeneraMax < 1 || rules.FamilyTypesMax < 1)
                throw new InvalidDataException(RulesFile + ": SpeciesPerGenusMax, MaxNotableSpecies, FamilyGeneraMax and FamilyTypesMax must be at least 1");
            return rules;
        }

        private static FloraNameData ParseNames(string[] lines)
        {
            var nouns = new Dictionary<FloraType, IReadOnlyList<string>>();
            var descriptors = new List<string>();
            var qualifiers = new Dictionary<string, List<FloraNameData.Qualifier>>(StringComparer.OrdinalIgnoreCase);
            var endings = new List<string>();
            string suffix = null;
            foreach (string[] row in Rows(lines))
            {
                if (row.Length < 3) throw new InvalidDataException(NamesFile + ": expected List,Key,item... but found: " + string.Join(",", row));
                var items = row.Skip(2).Where(i => i.Length > 0).ToList();
                switch (row[0].ToLowerInvariant())
                {
                    case "noun": nouns[ParseEnum<FloraType>(row[1], NamesFile)] = items; break;
                    case "descriptor": descriptors.AddRange(items); break;
                    case "qualifier":
                        if (items.Count != 2) throw new InvalidDataException(NamesFile + ": a qualifier needs a common word and an epithet: " + string.Join(",", row));
                        if (!qualifiers.ContainsKey(row[1])) qualifiers[row[1]] = new List<FloraNameData.Qualifier>();
                        qualifiers[row[1]].Add(new FloraNameData.Qualifier { Kind = row[1], Common = items[0], Epithet = items[1] });
                        break;
                    case "genusending": endings.AddRange(items); break;
                    case "familysuffix": suffix = items.FirstOrDefault(); break;
                    default: throw new InvalidDataException(NamesFile + ": unknown list '" + row[0] + "'");
                }
            }
            foreach (FloraType type in Enum.GetValues(typeof(FloraType)))
                if (!nouns.ContainsKey(type) || nouns[type].Count == 0) throw new InvalidDataException(NamesFile + ": no nouns for " + type);
            if (descriptors.Count == 0 || endings.Count == 0 || suffix == null || !qualifiers.ContainsKey("Any") || !qualifiers.ContainsKey("First"))
                throw new InvalidDataException(NamesFile + ": needs Descriptor, GenusEnding, FamilySuffix, and First and Any qualifiers");
            return new FloraNameData
            {
                Nouns = nouns,
                Descriptors = descriptors,
                Qualifiers = qualifiers.ToDictionary(q => q.Key, q => (IReadOnlyList<FloraNameData.Qualifier>)q.Value, StringComparer.OrdinalIgnoreCase),
                GenusEndings = endings,
                FamilySuffix = suffix
            };
        }
    }
}
