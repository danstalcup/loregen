using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LoreGen.Flora;
using LoreGen.Simulation;
using LoreGen.WorldGen;
using LoreGen.WorldGen.Generators;
using Xunit;
using Xunit.Abstractions;

namespace LoreGen.Tests.Flora
{
    /// <summary>
    /// Continent flora (World.FloraOf) and hectare surveys (World.SurveyFlora).
    /// </summary>
    public class FloraTests
    {
        private readonly ITestOutputHelper output;

        public FloraTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static SimEngine Generate(int seed, Action<SimEngine> configure = null)
        {
            var engine = new SimEngine(seed);
            engine.Configuration.GeneratorId = TectonicWorldGenerator.GeneratorId;
            configure?.Invoke(engine);
            engine.GenerateWorld();
            return engine;
        }

        // The largest continent by region count, for tests that want plenty of habitats
        private static Continent Largest(World world)
        {
            return world.Continents.OrderByDescending(c => c.Regions.Count).ThenBy(c => world.Continents.IndexOf(c)).First();
        }

        // Hectares on a continent's land: random 100 m blocks inside its subregions' 100 km blocks, the same every time
        private static List<WorldBlock> SampleHectares(World world, Continent continent, int count, int seed)
        {
            var rnd = new Random(seed);
            var tops = continent.Regions.SelectMany(r => world.SubregionsOf(r)).SelectMany(s => s.Blocks)
                .Where(b => b.Status.WaterStatus != WorldBlockWaterStatus.Water).OrderBy(b => b.TrueY).ThenBy(b => b.TrueX).ToList();
            var hectares = new List<WorldBlock>();
            for (int attempt = 0; attempt < count * 4 && hectares.Count < count; attempt++)
            {
                WorldBlock block = tops[rnd.Next(tops.Count)];
                while (!block.IsFinest)
                {
                    if (!world.EnsureChildren(block)) break;
                    block = block.ChildBlocks[rnd.Next(block.ChildBlocks.GetLength(0)), rnd.Next(block.ChildBlocks.GetLength(1))];
                }
                if (block.IsFinest && block.Status.WaterStatus != WorldBlockWaterStatus.Water && block.Status.Terrain != null
                    && block.Status.Region?.Continent == continent)
                    hectares.Add(block);
            }
            return hectares;
        }

        // The 100 m block at a position (in 100 m units), zooming in to make it
        private static WorldBlock Hectare(World world, int x, int y)
        {
            WorldBlock block = world.WorldBlock;
            while (!block.IsFinest)
            {
                world.EnsureChildren(block);
                block = block.ChildBlocks.Cast<WorldBlock>().First(c => x >= c.TrueX && x < c.TrueX + c.TrueWidth
                    && y >= c.TrueY && y < c.TrueY + c.TrueHeight);
            }
            return block;
        }

        // ---- Data -----------------------------------------------------------------------------------

        [Fact]
        public void DataLoadsWithEveryTypeAndTerrainType()
        {
            var engine = new SimEngine(1);
            FloraData data = engine.SimData.Flora;
            Assert.Equal(Enum.GetValues(typeof(FloraType)).Length, data.Types.Count);
            foreach (var type in engine.SimData.TerrainTypes)
                Assert.NotNull(data.RuleFor(type));
            Assert.Equal(10, data.Rules.MaxNotableSpecies);
            foreach (var info in data.Types.Values)
                Assert.Equal(1.0, info.RangeShares.Sum(), 6);
        }

        [Theory]
        [InlineData(6.0, "Dominant")]
        [InlineData(5.5, "Dominant")]
        [InlineData(5.49, "Abundant")]
        [InlineData(4.0, "Common")]
        [InlineData(3.0, "Occasional")]
        [InlineData(2.0, "Uncommon")]
        [InlineData(1.0, "Rare")]
        [InlineData(0.2, "Very Rare")]
        [InlineData(-0.1, null)]
        public void BandsNameAbundance(double abundance, string band)
        {
            Assert.Equal(band, new SimEngine(1).SimData.Flora.BandName(abundance));
        }

        [Fact]
        public void BadTerrainRuleIsReportedWithTheFileName()
        {
            var engine = new SimEngine(1);
            Func<string, string[]> lines = file => file == FloraData.TerrainRulesFile
                ? new[] { "Flats,Grass,Herb,Tree,,Ground:95-60,2,6" }
                : engine.SimData.LoadLines(file);
            var error = Assert.Throws<InvalidDataException>(() => FloraData.Load(lines, engine.SimData.LoadRules));
            Assert.Contains(FloraData.TerrainRulesFile, error.Message);
        }

        [Fact]
        public void RichnessShiftHitsTheTarget()
        {
            var species = new FloraSpecies();
            var eligible = new List<(FloraSpecies, double)> { (species, 5.0), (species, 4.5), (species, 4.0), (species, 3.0), (species, 2.0) };
            double shift = FloraSurveyor.RichnessShift(eligible, 2, 2);
            double expected = eligible.Sum(e => Math.Min(1, Math.Pow(10, e.Item2 + shift - 6)));
            Assert.Equal(2, expected, 3);
            Assert.Equal(2, FloraSurveyor.RichnessShift(eligible, 50, 2));
        }

        // ---- The catalogue ----------------------------------------------------------------------------

        [Fact]
        public void CatalogueKeepsToItsRules()
        {
            var engine = Generate(4242);
            World world = engine.World;
            FloraRules rules = engine.SimData.Flora.Rules;
            foreach (Continent continent in world.Continents)
            {
                ContinentFlora flora = world.FloraOf(continent);
                Assert.Same(flora, world.FloraOf(continent));
                if (flora.Species.Count == 0) continue;
                Assert.InRange(flora.Genera.Count, rules.IslandGeneraMin, rules.GeneraMax * 2);
                Assert.All(flora.Genera, g =>
                {
                    Assert.NotNull(g.Family);
                    Assert.False(string.IsNullOrWhiteSpace(g.Name));
                    Assert.False(string.IsNullOrWhiteSpace(g.CommonName));
                    Assert.InRange(g.Species.Count, 1, rules.SpeciesPerGenusMax);
                });
                Assert.All(flora.Families, f =>
                {
                    Assert.EndsWith(engine.SimData.Flora.Names.FamilySuffix, f.Name);
                    Assert.InRange(f.Genera.Count, 1, rules.FamilyGeneraMax);
                    Assert.InRange(f.Genera.Select(g => g.Type).Distinct().Count(), 1, rules.FamilyTypesMax);
                });
                Assert.Equal(flora.Species.Count, flora.Species.Select(s => s.Binomial).Distinct().Count());
                Assert.Equal(flora.Genera.Count, flora.Genera.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.All(flora.Species, s =>
                {
                    if (s.Range == RangeKind.Regional) Assert.NotEmpty(s.HomeRegions);
                    if (s.Range == RangeKind.Local) Assert.InRange(s.HomeSubregions.Count, 1, rules.LocalHomesMax);
                    if (s.Range == RangeKind.Endemic) Assert.Single(s.HomeSubregions);
                    Assert.All(s.HomeRegions, r => Assert.Same(continent, r.Continent));
                    Assert.All(s.HomeSubregions, h => Assert.Same(continent, h.Region.Continent));
                });
            }
        }

        [Fact]
        public void SameSeedGivesTheSameFloraAndSurveys()
        {
            var a = Generate(777);
            var b = Generate(777);
            Continent ca = Largest(a.World), cb = b.World.Continents[a.World.Continents.IndexOf(ca)];
            ContinentFlora fa = a.World.FloraOf(ca), fb = b.World.FloraOf(cb);
            Assert.Equal(fa.Species.Select(s => s.Binomial + "|" + s.Genus.CommonName + "|" + s.Range + "|" + s.BaseAbundance),
                         fb.Species.Select(s => s.Binomial + "|" + s.Genus.CommonName + "|" + s.Range + "|" + s.BaseAbundance));

            foreach (WorldBlock hectare in SampleHectares(a.World, ca, 25, 5))
            {
                FloraSurvey sa = a.World.SurveyFlora(hectare);
                FloraSurvey sb = b.World.SurveyFlora(Hectare(b.World, hectare.TrueX, hectare.TrueY));
                Assert.Equal(sa.Entries.Select(e => e.Species.Binomial + "|" + e.CommonName + "|" + e.Cover + "|" + e.Stems),
                             sb.Entries.Select(e => e.Species.Binomial + "|" + e.CommonName + "|" + e.Cover + "|" + e.Stems));
                Assert.Equal(sa.Label, sb.Label);
            }
        }

        [Fact]
        public void FloraDoesNotDependOnWhatWasLookedAtFirst()
        {
            var a = Generate(31337);
            var b = Generate(31337);
            // b looks at every continent's flora in reverse order first
            foreach (Continent c in b.World.Continents.AsEnumerable().Reverse()) b.World.FloraOf(c);
            Continent ca = Largest(a.World), cb = b.World.Continents[a.World.Continents.IndexOf(ca)];
            Assert.Equal(a.World.FloraOf(ca).Species.Select(s => s.Binomial), b.World.FloraOf(cb).Species.Select(s => s.Binomial));
        }

        // ---- Surveys ----------------------------------------------------------------------------------

        [Theory]
        [InlineData(4242)]
        [InlineData(99)]
        public void SurveysMeetTheirTerrainRules(int seed)
        {
            var engine = Generate(seed);
            World world = engine.World;
            Continent continent = Largest(world);
            FloraData data = engine.SimData.Flora;
            ContinentFlora flora = world.FloraOf(continent);
            int surveyed = 0;
            foreach (WorldBlock hectare in SampleHectares(world, continent, 150, seed))
            {
                FloraSurvey survey = world.SurveyFlora(hectare);
                Assert.NotNull(survey);
                surveyed++;
                TerrainFloraRule rule = data.RuleFor(hectare.Status.Terrain.TerrainType);
                Assert.InRange(survey.Entries.Count, 0, data.Rules.MaxNotableSpecies);
                Assert.Equal(survey.Entries.Count, survey.Entries.Select(e => e.Species).Distinct().Count());

                // Required types are there
                foreach (var requirement in rule.Requires)
                    if (flora.Species.Any(s => requirement.Contains(s.Type)))
                        Assert.Contains(survey.Entries, e => requirement.Contains(e.Species.Type));

                // Nothing the terrain excludes, and no layer over 100%
                Assert.DoesNotContain(survey.Entries, e => !rule.Allows(e.Species.Type));
                foreach (var layer in survey.Entries.GroupBy(e => e.Layer))
                    Assert.True(layer.Sum(e => e.Cover) <= 1 + 1e-9, layer.Key + " cover over 100% in " + hectare.Status.Terrain.Name);

                // Stems for counted types only, and a vine only with something to climb
                Assert.All(survey.Entries, e => Assert.Equal(data.Types[e.Species.Type].CountMode == CountMode.Count, e.Stems.HasValue));
                if (survey.Entries.Any(e => e.Species.Type == FloraType.Vine))
                    Assert.Contains(survey.Entries, e => e.Layer == FloraLayer.Canopy || e.Layer == FloraLayer.Shrub);

                // An endemic species only at home
                Assert.All(survey.Entries.Where(e => e.Species.Range == RangeKind.Endemic && !e.Required),
                    e => Assert.Contains(world.SubregionAt(hectare), e.Species.HomeSubregions));
            }
            Assert.True(surveyed >= 100, "only " + surveyed + " hectares surveyed");
        }

        [Fact]
        public void TypicalHectaresHoldAHandfulOfSpecies()
        {
            var engine = Generate(4242);
            World world = engine.World;
            Continent continent = Largest(world);
            var counts = SampleHectares(world, continent, 200, 11).Select(h => world.SurveyFlora(h).Entries.Count).ToList();
            double mean = counts.Average();
            Assert.InRange(mean, 1.5, 8);
            Assert.True(counts.Count(c => c > 0) > counts.Count * 0.7, "too many bare hectares");
        }

        [Fact]
        public void LargerBlocksListCharacteristicSpecies()
        {
            var engine = Generate(4242);
            World world = engine.World;
            Continent continent = Largest(world);
            WorldBlock block = continent.Regions.SelectMany(r => world.SubregionsOf(r)).SelectMany(s => s.Blocks)
                .First(b => b.Status.WaterStatus != WorldBlockWaterStatus.Water && b.Status.Terrain.TerrainType.Name != "Glacier");
            var list = world.CharacteristicFlora(block, 12);
            Assert.NotEmpty(list);
            Assert.True(list.Count <= 12);
            Assert.Equal(list.Select(p => p.Abundance).OrderByDescending(a => a), list.Select(p => p.Abundance));
            Assert.All(list, p => Assert.NotNull(p.Band));
            Assert.Empty(world.CharacteristicFlora(WaterBlock(world), 12));
        }

        [Fact]
        public void AreasListTheirSpeciesMostAbundantFirst()
        {
            var engine = Generate(4242);
            World world = engine.World;
            Continent continent = Largest(world);
            ContinentFlora flora = world.FloraOf(continent);
            var whole = flora.AcrossContinent();
            Assert.NotEmpty(whole);
            Assert.Same(whole, flora.AcrossContinent());
            Assert.Equal(whole.Select(p => p.Abundance).OrderByDescending(a => a), whole.Select(p => p.Abundance));
            Assert.All(whole, p => Assert.InRange(p.Abundance, 0, 6));

            Region region = continent.Regions.First(r => world.SubregionsOf(r).Count > 1);
            var inRegion = flora.AcrossRegion(region);
            Assert.NotEmpty(inRegion);
            // An endemic species shows up only where its home is
            Assert.All(inRegion.Where(p => p.Species.Range == RangeKind.Endemic), p => Assert.Contains(p.Species.HomeSubregions, h => h.Region == region));
            foreach (Subregion sub in world.SubregionsOf(region))
            {
                var inSub = flora.AcrossSubregion(sub);
                Assert.All(inSub.Where(p => p.Species.Range == RangeKind.Endemic), p => Assert.Contains(sub, p.Species.HomeSubregions));
                // A region holds at least as many hectares of a species as any of its subregions (a species rare in one
                // subregion can fall off the region's list when spread over all of it)
                Assert.All(inSub, p =>
                {
                    var r = inRegion.FirstOrDefault(x => x.Species == p.Species);
                    if (r != null) Assert.True(r.ExpectedHectares >= p.ExpectedHectares - 1e-6);
                    else Assert.True(p.Abundance < 2, p.Species.Binomial + " is " + p.Band + " in " + sub.Name + " but missing from " + region.Name);
                });
            }
            Assert.Throws<ArgumentException>(() => flora.AcrossRegion(world.Continents.First(c => c != continent).Regions[0]));
        }

        private static WorldBlock WaterBlock(World world)
        {
            return world.WorldBlock.ChildBlocks.Cast<WorldBlock>().First(b => b.Status.WaterStatus == WorldBlockWaterStatus.Water);
        }

        [Fact]
        public void SurveyRefusesBlocksLargerThanAHectare()
        {
            var engine = Generate(4242);
            World world = engine.World;
            WorldBlock land = world.WorldBlock.ChildBlocks.Cast<WorldBlock>().First(b => b.Status.Region != null && b.Status.WaterStatus != WorldBlockWaterStatus.Water);
            Assert.Throws<ArgumentException>(() => world.SurveyFlora(land));
            WorldBlock water = WaterBlock(world);
            Assert.Null(world.SurveyFlora(Hectare(world, water.TrueX, water.TrueY)));
        }

        [Fact]
        public void PhoneticWorldsNameTheirPlants()
        {
            var engine = Generate(4242, e => e.Configuration.LanguageStyle = LoreGen.Lang.LanguageStyle.Phonetic);
            ContinentFlora flora = engine.World.FloraOf(Largest(engine.World));
            Assert.NotEmpty(flora.Species);
            Assert.All(flora.Genera, g => Assert.Matches("^[A-Z][a-z]+$", g.Name));
        }

        // ---- Report (prints a summary, for tuning by eye) ----------------------------------------------------

        [Fact]
        public void Report()
        {
            var engine = Generate(4242);
            World world = engine.World;
            foreach (Continent continent in world.Continents)
            {
                ContinentFlora flora = world.FloraOf(continent);
                output.WriteLine(continent.Name + ": " + continent.Regions.Count + " regions, " + flora.Families.Count + " families, " + flora.Genera.Count + " genera, " + flora.Species.Count + " species; types "
                    + string.Join(", ", flora.Genera.GroupBy(g => g.Type).Select(g => g.Key + " " + g.Count())) + "; ranges "
                    + string.Join(", ", flora.Species.GroupBy(s => s.Range).OrderBy(g => g.Key).Select(g => g.Key + " " + g.Count())));
            }
            Continent largest = Largest(world);
            ContinentFlora big = world.FloraOf(largest);
            foreach (FloraFamily family in big.Families.Take(6))
            {
                output.WriteLine("  " + family.Name);
                foreach (FloraGenus g in family.Genera)
                    output.WriteLine("    " + g.Name + " (" + g.CommonName + ", " + g.Type + "): " + string.Join("; ", g.Species.Select(s => s.Binomial + " = " + big.CommonName(s, null) + " [" + s.Range + ", " + s.BaseAbundance.ToString("0.0") + "]")));
            }
            var hectares = SampleHectares(world, largest, 200, 11);
            var surveys = hectares.Select(h => world.SurveyFlora(h)).ToList();
            foreach (var group in surveys.GroupBy(s => s.Block.Status.Terrain.TerrainType.Name).OrderBy(g => g.Key))
                output.WriteLine(group.Key + ": " + group.Count() + " ha, species/ha mean " + group.Average(s => s.Entries.Count).ToString("0.0")
                    + " (" + group.Min(s => s.Entries.Count) + "-" + group.Max(s => s.Entries.Count) + "), shift " + group.Average(s => s.RichnessShift).ToString("0.00")
                    + ", required adds " + group.Sum(s => s.Entries.Count(e => e.Required)));
            foreach (FloraSurvey survey in surveys.Where(s => s.Entries.Count > 0).Take(8))
            {
                output.WriteLine(survey.Block.Status.Terrain.Name + " -> " + survey.Label);
                foreach (FloraSurveyEntry e in survey.Entries)
                    output.WriteLine("    " + e.Layer + " " + e.CommonName + " (" + e.Species.Binomial + ") " + e.Band + " " + (e.Stems.HasValue ? e.Stems + " stems" : (e.Cover * 100).ToString("0") + "%") + (e.Required ? " *" : ""));
            }
        }
    }
}
