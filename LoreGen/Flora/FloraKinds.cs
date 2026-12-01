namespace LoreGen.Flora
{
    /// <summary>
    /// A plant's growth form. Every genus has exactly one, which decides how it is counted and which layer it grows in.
    /// </summary>
    public enum FloraType
    {
        /// <summary>Trees, counted in stems, in the canopy.</summary>
        Tree,
        /// <summary>Shrubs and bushes, by cover, in the shrub layer.</summary>
        Shrub,
        /// <summary>Cacti and other succulents, counted in stems, in the shrub layer.</summary>
        Succulent,
        /// <summary>Grasses, sedges and rushes, by cover, on the ground.</summary>
        Grass,
        /// <summary>Wildflowers and other non-grass ground plants, by cover.</summary>
        Herb,
        /// <summary>Ferns, by cover, on the ground.</summary>
        Fern,
        /// <summary>Mosses and lichens, by cover, on the surface: rock, bare ground, the forest floor.</summary>
        MossLichen,
        /// <summary>Vines and creepers, by cover of the layer they climb.</summary>
        Vine,
        /// <summary>Reeds, lilies and other plants of standing water, by cover.</summary>
        Aquatic
    }

    /// <summary>Whether a flora type is counted in stems or by the share of its layer it covers.</summary>
    public enum CountMode
    {
        /// <summary>Stems per hectare.</summary>
        Count,
        /// <summary>Share of its layer covered.</summary>
        Cover
    }

    /// <summary>
    /// A layer of vegetation, top to bottom. Cover is capped at 100% within each layer, so a forest can have both a full
    /// canopy and a full fern floor.
    /// </summary>
    public enum FloraLayer
    {
        /// <summary>Tree crowns.</summary>
        Canopy,
        /// <summary>Shrubs and large succulents.</summary>
        Shrub,
        /// <summary>Grasses, herbs and ferns.</summary>
        Ground,
        /// <summary>Mosses and lichens on rock and soil.</summary>
        Surface,
        /// <summary>Plants of standing water.</summary>
        Water,
        /// <summary>Vines: a share of whichever of the canopy or shrub layer they climb.</summary>
        Host
    }

    /// <summary>How big a genus' plants are, which sets their crown area when cover is turned into stems.</summary>
    public enum SizeClass
    {
        /// <summary>Small plants.</summary>
        Small,
        /// <summary>Medium plants.</summary>
        Medium,
        /// <summary>Large plants.</summary>
        Large
    }

    /// <summary>How localised a species is across its continent.</summary>
    public enum RangeKind
    {
        /// <summary>Found across the whole continent.</summary>
        Widespread,
        /// <summary>At home in a few regions, scarce elsewhere.</summary>
        Regional,
        /// <summary>At home in a few subregions, rare elsewhere.</summary>
        Local,
        /// <summary>Found in one subregion only.</summary>
        Endemic
    }

    /// <summary>How much plant life a climate carries, which scales the number of notable species in a hectare.</summary>
    public enum ClimateLife
    {
        /// <summary>Few species.</summary>
        Sparse,
        /// <summary>The usual number.</summary>
        Moderate,
        /// <summary>Many species.</summary>
        Dense
    }
}
