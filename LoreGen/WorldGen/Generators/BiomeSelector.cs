using System;
using System.Collections.Generic;

using LoreGen.Randomizer;
using LoreGen.Terrains;

namespace LoreGen.WorldGen.Generators
{
    /// <summary>
    /// Chooses the biome that best fits a climate. The biome data covers only some combinations of temperature,
    /// precipitation and contour, so this picks the nearest one that exists.
    /// </summary>
    internal static class BiomeSelector
    {
        /// <summary>
        /// The contour class for a region from its terrain roughness (its mean elevation plus the spread of its elevations).
        /// </summary>
        public static BiomeContour Contour(double roughness, NoiseGeneratorRules rules)
        {
            if (roughness >= rules.ContourMountainousFrom) return BiomeContour.Mountainous;
            if (roughness >= rules.ContourJaggedFrom) return BiomeContour.Jagged;
            if (roughness >= rules.ContourHillyFrom) return BiomeContour.Hilly;
            if (roughness >= rules.ContourFlatFrom) return BiomeContour.Flat;
            return BiomeContour.Lowlands;
        }

        /// <summary>
        /// The closest biome by weighted distance in (temperature, precipitation, contour) steps, less BiomeTerrainWeight
        /// times how well the biome fits the terrain (0 to 1, if given). If several are equally close, one is picked at random.
        /// </summary>
        public static Biome Choose(IList<Biome> biomes, BiomeTemperature temperature, BiomePrecipitation precipitation, BiomeContour contour, NoiseGeneratorRules rules, Rnd rnd,
            Func<Biome, double> terrainFit = null)
        {
            if (biomes == null || biomes.Count == 0) throw new InvalidOperationException("There are no biomes to choose from.");

            List<Biome> closest = new List<Biome>();
            double best = double.MaxValue;
            foreach (Biome biome in biomes)
            {
                double distance = Distance(biome, temperature, precipitation, contour, rules, terrainFit);
                if (distance < best - 1e-9)
                {
                    best = distance;
                    closest.Clear();
                    closest.Add(biome);
                }
                else if (distance <= best + 1e-9)
                {
                    closest.Add(biome);
                }
            }
            return closest[rnd.Unweighted(closest.Count)];
        }

        // How far a biome is from what a region wants: lower is better
        private static double Distance(Biome biome, BiomeTemperature temperature, BiomePrecipitation precipitation, BiomeContour contour,
            NoiseGeneratorRules rules, Func<Biome, double> terrainFit)
        {
            return rules.BiomeTemperatureWeight * Math.Abs((int)temperature - (int)biome.Temperature)
                 + rules.BiomePrecipitationWeight * Math.Abs((int)precipitation - (int)biome.Precipitation)
                 + rules.BiomeContourWeight * Math.Abs((int)contour - (int)biome.Contour)
                 - (terrainFit != null ? rules.BiomeTerrainWeight * terrainFit(biome) : 0.0);
        }

        /// <summary>
        /// For the generation log: the biomes closest to what a region wants, best first, with the distance
        /// <see cref="Choose"/> judges them by and its parts. Draws no random numbers.
        /// </summary>
        public static List<Diagnostics.LogData> Ranked(IList<Biome> biomes, BiomeTemperature temperature, BiomePrecipitation precipitation, BiomeContour contour,
            NoiseGeneratorRules rules, Func<Biome, double> terrainFit, int count)
        {
            List<(Biome Biome, double Distance)> all = new List<(Biome, double)>();
            foreach (Biome biome in biomes) all.Add((biome, Distance(biome, temperature, precipitation, contour, rules, terrainFit)));
            all.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            List<Diagnostics.LogData> ranked = new List<Diagnostics.LogData>();
            for (int i = 0; i < Math.Min(count, all.Count); i++)
            {
                Biome b = all[i].Biome;
                ranked.Add(new Diagnostics.LogData
                {
                    { "biome", b },
                    { "distance", all[i].Distance },
                    { "temperature", b.Temperature },
                    { "precipitation", b.Precipitation },
                    { "contour", b.Contour },
                    { "terrainFit", terrainFit != null ? (object)terrainFit(b) : null }
                });
            }
            return ranked;
        }
    }
}
