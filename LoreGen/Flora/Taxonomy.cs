using System;
using System.Collections.Generic;

using LoreGen.WorldGen;

namespace LoreGen.Flora
{
    /// <summary>
    /// A family: a lineage of genera that look related. Its genera have at most a few flora types between them, as real
    /// families mix trees, shrubs and herbs.
    /// </summary>
    public sealed class FloraFamily
    {
        internal FloraFamily(string name)
        {
            Name = name;
        }

        /// <summary>Its scholarly name, for example "Argentaceae".</summary>
        public string Name { get; internal set; }

        /// <summary>Its genera.</summary>
        public IReadOnlyList<FloraGenus> Genera { get { return genera; } }

        internal readonly List<FloraGenus> genera = new List<FloraGenus>();

        /// <inheritdoc/>
        public override string ToString() { return Name; }
    }

    /// <summary>
    /// A genus: plants of one flora type that look alike (all oaks, all spruces). It sets the climate its species live in,
    /// which they each shift a little.
    /// </summary>
    public sealed class FloraGenus
    {
        /// <summary>Its scholarly name, for example "Argentis".</summary>
        public string Name { get; internal set; }

        /// <summary>The family it belongs to.</summary>
        public FloraFamily Family { get; internal set; }

        /// <summary>Its growth form.</summary>
        public FloraType Type { get; internal set; }

        /// <summary>How big its plants are.</summary>
        public SizeClass Size { get; internal set; }

        /// <summary>The temperature (0 coldest to 1 hottest) it does best at.</summary>
        public double OptimumTemperature { get; internal set; }

        /// <summary>The moisture (0 driest to 1 wettest) it does best at.</summary>
        public double OptimumMoisture { get; internal set; }

        /// <summary>How far from its optimum temperature it can grow.</summary>
        public double TemperatureTolerance { get; internal set; }

        /// <summary>How far from its optimum moisture it can grow.</summary>
        public double MoistureTolerance { get; internal set; }

        /// <summary>The highest elevation (0 sea level to 1 the world's highest) it grows at: a treeline for trees.</summary>
        public double MaxElevation { get; internal set; } = 1;

        /// <summary>The Abundance of its most abundant species.</summary>
        public double TopAbundance { get; internal set; }

        /// <summary>Its continent-wide common name, for example "Silverbark".</summary>
        public string CommonName { get; internal set; }

        /// <summary>Its species; the first is its most widespread and abundant ("Common") one.</summary>
        public IReadOnlyList<FloraSpecies> Species { get { return species; } }

        internal readonly List<FloraSpecies> species = new List<FloraSpecies>();

        /// <summary>Fixed by the world seed and the continent, for anything random about it.</summary>
        public int Seed { get; internal set; }

        /// <inheritdoc/>
        public override string ToString() { return Name; }
    }

    /// <summary>
    /// A species: one kind of plant, belonging to one continent.
    /// </summary>
    public sealed class FloraSpecies
    {
        /// <summary>Its genus.</summary>
        public FloraGenus Genus { get; internal set; }

        /// <summary>Its growth form (its genus').</summary>
        public FloraType Type { get { return Genus.Type; } }

        /// <summary>The second part of its scholarly name, for example "pallida".</summary>
        public string Epithet { get; internal set; }

        /// <summary>Its scholarly name, for example "Argentis pallida".</summary>
        public string Binomial { get { return Genus.Name + " " + Epithet; } }

        /// <summary>
        /// The word that tells it apart from its siblings in common names ("Pale" in "Pale Silverbark"), or null for the only
        /// species of its genus.
        /// </summary>
        public string Qualifier { get; internal set; }

        /// <summary>The temperature it does best at.</summary>
        public double OptimumTemperature { get; internal set; }

        /// <summary>The moisture it does best at.</summary>
        public double OptimumMoisture { get; internal set; }

        /// <summary>How far from its optimum temperature it can grow.</summary>
        public double TemperatureTolerance { get; internal set; }

        /// <summary>How far from its optimum moisture it can grow.</summary>
        public double MoistureTolerance { get; internal set; }

        /// <summary>The highest elevation it grows at.</summary>
        public double MaxElevation { get; internal set; } = 1;

        /// <summary>Its Abundance before any shift for place, climate or terrain.</summary>
        public double BaseAbundance { get; internal set; }

        /// <summary>How localised it is.</summary>
        public RangeKind Range { get; internal set; }

        /// <summary>For a regional species, the regions it is at home in; empty otherwise.</summary>
        public IReadOnlyCollection<Region> HomeRegions { get; internal set; } = Array.Empty<Region>();

        /// <summary>For a local or endemic species, the subregions it is at home in; empty otherwise.</summary>
        public IReadOnlyCollection<Subregion> HomeSubregions { get; internal set; } = Array.Empty<Subregion>();

        /// <summary>Its position in its continent's list of species.</summary>
        public int Index { get; internal set; }

        /// <summary>Fixed by the world seed, the continent and the species, for anything random about it.</summary>
        public int Seed { get; internal set; }

        /// <summary>
        /// How well a climate suits it: 0 at its optimum, falling with the square of the distance (steepness times the sum
        /// of the squared distances over the tolerances), or null where it cannot grow at all (outside either tolerance, or
        /// above its highest elevation).
        /// </summary>
        public double? ClimateFit(double temperature, double moisture, double? elevation, double steepness)
        {
            if (elevation.HasValue && elevation.Value > MaxElevation) return null;
            double dt = (temperature - OptimumTemperature) / TemperatureTolerance;
            double dm = (moisture - OptimumMoisture) / MoistureTolerance;
            if (Math.Abs(dt) > 1 || Math.Abs(dm) > 1) return null;
            return -steepness * (dt * dt + dm * dm);
        }

        /// <summary>Like <see cref="ClimateFit"/> but never null: how badly it fits where it cannot grow, for fallbacks.</summary>
        public double LooseClimateFit(double temperature, double moisture, double? elevation, double steepness)
        {
            double dt = (temperature - OptimumTemperature) / TemperatureTolerance;
            double dm = (moisture - OptimumMoisture) / MoistureTolerance;
            double above = elevation.HasValue ? Math.Max(0, elevation.Value - MaxElevation) * 10 : 0;
            return -steepness * (dt * dt + dm * dm + above);
        }

        /// <inheritdoc/>
        public override string ToString() { return Binomial; }
    }
}
