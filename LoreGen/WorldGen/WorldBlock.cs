using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LoreGen.Drawing;

using LoreGen.Simulation;
using LoreGen.Randomizer;
using LoreGen.Terrains;

namespace LoreGen.WorldGen
{
    /// <summary>
    /// A block of area in the simulated world   
    /// </summary>
    public class WorldBlock
    {
        /// <summary>
        /// Metres in one true unit. TrueX, TrueY, TrueWidth and TrueHeight are all counted in these 100 m units.
        /// </summary>
        public const int MetresPerTrueUnit = 100;

        /// <summary>
        /// The smallest block, in true units: 1, a 100 m x 100 m square. Blocks are never split finer than this.
        /// </summary>
        public const int FinestTrueSize = 1;

        /// <summary>
        /// The depth of the finest blocks in a world of the usual layout (top-level blocks 1000 km across, each level ten
        /// times finer): 1000 km, 100 km, 10 km, 1 km, then 100 m at depth 5.
        /// </summary>
        public const int FinestDepth = 5;

        /// <summary>
        /// Width of the block in metres.
        /// </summary>
        public long WidthInMetres { get { return (long)TrueWidth * MetresPerTrueUnit; } }

        /// <summary>
        /// Height of the block in metres.
        /// </summary>
        public long HeightInMetres { get { return (long)TrueHeight * MetresPerTrueUnit; } }

        /// <summary>
        /// Whether this block is as small as blocks get (<see cref="FinestTrueSize"/>), so it can have no children.
        /// </summary>
        public bool IsFinest { get { return TrueWidth <= FinestTrueSize || TrueHeight <= FinestTrueSize; } }

        /// <summary>
        /// Whether this block can be split into a grid of children each at least <see cref="FinestTrueSize"/> across.
        /// </summary>
        public bool CanSubdivide { get { return TrueWidth >= Width * FinestTrueSize && TrueHeight >= Height * FinestTrueSize && !IsFinest; } }

        /// <summary>
        /// The block's size in words, such as "1000 km", "10 km" or "100 m" (its width; blocks are square apart from the
        /// last row and column of an uneven grid).
        /// </summary>
        public string ScaleName { get { return DescribeLength(WidthInMetres); } }

        /// <summary>
        /// A length in metres in words: whole kilometres as "km", anything shorter as "m".
        /// </summary>
        public static string DescribeLength(long metres)
        {
            if (metres >= 1000 && metres % 1000 == 0) return (metres / 1000) + " km";
            if (metres >= 1000) return (metres / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " km";
            return metres + " m";
        }

        /// <summary>
        /// Global X coordinate (in 100m blocks)
        /// </summary>
        public int TrueX;
        /// <summary>
        /// Global Y coordinate (in 100m blocks)
        /// </summary>
        public int TrueY;
        /// <summary>
        /// X coordinate within the parent block's children
        /// </summary>
        public int X;
        /// <summary>
        /// Y coordinate within the parent block's children
        /// </summary>
        public int Y;
        /// <summary>
        /// Depth level of this block. The global block = 0.
        /// </summary>
        public int Depth;
        /// <summary>
        /// Height of the grid of children blocks.
        /// </summary>
        public int Height;
        /// <summary>
        /// Width of the grid of children blocks.
        /// </summary>
        public int Width;
        /// <summary>
        /// Area of the grid of children blocks.
        /// </summary>
        public int Area
        {
            get
            {
                return Height * Width;
            }
        }
        /// <summary>
        /// Height of the block in 100m blocks.
        /// </summary>
        public int TrueHeight;
        /// <summary>
        /// Width of the block in 100m blocks.
        /// </summary>
        public int TrueWidth;
        /// <summary>
        /// The global max X coordinate of this block (in 100m blocks).
        /// </summary>
        public int TrueXMax
        {
            get
            {
                return TrueX + TrueWidth;
            }
        }
        /// <summary>
        /// The global max Y coordinate of this block (in 100m blocks).
        /// </summary>
        public int TrueYMax
        {
            get
            {
                return TrueY + TrueHeight;
            }
        }
        /// <summary>
        /// The area of this block in 100m x 100m segments.
        /// </summary>
        public long TrueArea
        {
            get
            {
                return ((long)TrueWidth) * ((long)TrueHeight);
            }
        }
        /// <summary>
        /// Parent block of this block.
        /// </summary>
        public WorldBlock ParentBlock;
        /// <summary>
        /// Children blocks of this block.
        /// </summary>
        public WorldBlock[,] ChildBlocks;
        private WorldBlockStatus status;

        /// <summary>
        /// Status/information of this block. A status belongs to one block (assigning it makes this block its owner), so
        /// changes to it can be recorded in the generation log against this block.
        /// </summary>
        public WorldBlockStatus Status
        {
            get { return status; }
            set
            {
                status = value;
                if (value != null) value.Owner = this;
            }
        }
        /// <summary>
        /// ID number of this block.
        /// </summary>
        public int ID;
        /// <summary>
        /// Entity this block represents.
        /// </summary>
        public WorldEntity Entity;
        /// <summary>
        /// Simulation engine.
        /// </summary>
        public SimEngine SimEngine;        
        private WorldRules Rules
        {
            get
            {
                return SimEngine.SimData.WorldRules;
            }
        }
        private Rnd Rnd
        {
            get
            {
                return SimEngine.Rnd;
            }
        }


        /// <summary>
        /// General constructor
        /// </summary>
        /// <param name="ParentBlock">Parent block</param>
        /// <param name="X">X among the parent block's children</param>
        /// <param name="Y">Y among the parent block's children</param>
        public WorldBlock(WorldBlock ParentBlock, int X, int Y)
        {
            this.ParentBlock = ParentBlock;
            this.SimEngine = ParentBlock.SimEngine;
            this.Status = ParentBlock.Status.Copy();
            Depth = ParentBlock.Depth + 1;
            this.X = X;
            this.Y = Y;
            this.Width = 10;
            this.Height = 10;
            TrueWidth = ParentBlock.TrueWidth / ParentBlock.Width;
            TrueHeight = ParentBlock.TrueHeight / ParentBlock.Height;
            TrueX = ParentBlock.TrueX + (X * TrueWidth);
            TrueY = ParentBlock.TrueY + (Y * TrueHeight);
            if (X == ParentBlock.Width - 1)
            {
                TrueWidth += ParentBlock.TrueWidth % ParentBlock.Width;
            }
            if (Y == ParentBlock.Height - 1)
            {
                TrueHeight += ParentBlock.TrueHeight % ParentBlock.Height;
            }
        }

        /// <summary>
        /// Constructor for the main world block ONLY
        /// </summary>
        /// <param name="World"></param>
        /// <param name="TrueWidth"></param>
        /// <param name="TrueHeight"></param>
        public WorldBlock(World World, int TrueWidth, int TrueHeight)
        {
            SimEngine = World.SimEngine;
            Entity = World;
            Status = new WorldBlockStatus();
            Depth = 0;
            X = 0;
            Y = 0;
            TrueX = 0;
            TrueY = 0;
            this.TrueHeight = TrueHeight;
            this.TrueWidth = TrueWidth;
            Width = TrueWidth / SimEngine.SimData.WorldRules.ZoomScaleLarge;
            Height = TrueHeight / SimEngine.SimData.WorldRules.ZoomScaleLarge;
            ID = 1;
            Status.WaterStatus = WorldBlockWaterStatus.Coastline;
        }

        public void InitializeChildBlocks()
        {
            ChildBlocks = new WorldBlock[Width, Height];
            for (int i = 0; i < Width; i++)
            {
                for (int j = 0; j < Height; j++)
                {
                    ChildBlocks[i, j] = new WorldBlock(this, i, j);     
                    if(Status.Region != null && Status.Region.Biome != null)
                    {
                        ChildBlocks[i, j].Status.Terrain = Status.Region.Biome.TerrainPattern.Get();
                    }
                }                
            }
            foreach(WorldBlock wb in ChildBlocksAsList().Where(cb => cb.Status.WaterStatus == WorldBlockWaterStatus.Land))
            {
                WorldBlock[] Neighbors = wb.SurroundingBlocks();
                foreach(WorldBlock Neighbor in Neighbors)
                {
                    if(Neighbor != null && Neighbor.Status.WaterStatus == WorldBlockWaterStatus.Water)
                    {
                        wb.Status.WaterStatus = WorldBlockWaterStatus.Coastline;
                    }
                }
            }
        }

        /// <summary>
        /// Makes the grid of children, each starting as a copy of this block's status (and nothing else: no terrain is
        /// drawn). For detailers, which then fill in each child's status.
        /// </summary>
        internal void CreateChildGrid()
        {
            ChildBlocks = new WorldBlock[Width, Height];
            for (int i = 0; i < Width; i++)
                for (int j = 0; j < Height; j++)
                    ChildBlocks[i, j] = new WorldBlock(this, i, j);
        }

        /// <summary>
        /// The world this block is part of (found from the top-level world block).
        /// </summary>
        public World World
        {
            get
            {
                WorldBlock root = this;
                while (root.ParentBlock != null) root = root.ParentBlock;
                return root.Entity as World;
            }
        }

        /// <summary>
        /// This block's ancestor at the given depth, or this block itself if it is at that depth.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The depth is negative or deeper than this block</exception>
        public WorldBlock AncestorAt(int depth)
        {
            if (depth < 0 || depth > Depth) throw new ArgumentOutOfRangeException("depth", "A block at depth " + Depth + " has no ancestor at depth " + depth + ".");
            WorldBlock block = this;
            while (block.Depth > depth) block = block.ParentBlock;
            return block;
        }

        /// <summary>
        /// Provides a list containing the IDs of this block and all of the parent blocks. This set of values is unique to this block.
        /// </summary>
        /// <returns>A list of ID values of blocks, starting with the parent-most block and ending with this block</returns>
        public List<int> FullID()
        {

            List<int> FullIDTemp;

            if (ParentBlock == null)
            {
                FullIDTemp = new List<int>();
            }
            else
            {
                FullIDTemp = ParentBlock.FullID();
            }
            FullIDTemp.Add(ID);
            return FullIDTemp;

        }

        public WorldBlock North(bool ForceChildBlockCreation=false)
        {
            if (ParentBlock == null)
            {
                return null;
            }
            if (Y != 0)
            {
                return ParentBlock.ChildBlocks[X, Y - 1];
            }
            if (ParentBlock.ParentBlock == null)
            {
                return null;
            }
            WorldBlock b = ParentBlock.North();
            if (b == null)
            {
                return null;
            }
            if (b == null) 
            {
                return null;
            }
            if( b.ChildBlocks == null) 
            {
                if(!ForceChildBlockCreation)
                {
                    return null;
                }
                else
                {
                    b.InitializeChildBlocks();                    
                }
            }
            if (b.Width != ParentBlock.Width || b.TrueWidth != ParentBlock.TrueWidth)
            {
                throw new Exception("Widths do not match up! Cannot get southern block!");
            }
            return b.ChildBlocks[X, b.Height - 1];            
        }

        public WorldBlock South(bool ForceChildBlockCreation = false)
        {
            if (ParentBlock == null)
            {
                return null;
            }
            if (Y != ParentBlock.Height-1)
            {
                return ParentBlock.ChildBlocks[X, Y + 1];
            }
            if (ParentBlock.ParentBlock == null)
            {
                return null;
            }
            WorldBlock b = ParentBlock.South();
            if (b == null)
            {
                return null;
            }
            if (b.ChildBlocks == null)
            {
                if (!ForceChildBlockCreation)
                {
                    return null;
                }
                else
                {
                    b.InitializeChildBlocks();                    
                }
            }
            if (b.Width != ParentBlock.Width || b.TrueWidth != ParentBlock.TrueWidth)
            {
                throw new Exception("Widths do not match up! Cannot get northern block!");
            }
            return b.ChildBlocks[X, 0];
        }

        public WorldBlock West(bool ForceChildBlockCreation = false)
        {
            if (ParentBlock == null)
            {
                return null;
            }
            if (X != 0)
            {
                return ParentBlock.ChildBlocks[X - 1, Y];
            }
            if (ParentBlock.ParentBlock == null)
            {
                return null;
            }
            WorldBlock b = ParentBlock.West();
            if (b == null)
            {
                return null;
            }
            if (b.ChildBlocks == null)
            {
                if (!ForceChildBlockCreation)
                {
                    return null;
                }
                else
                {
                    b.InitializeChildBlocks();                    
                }
            }
            if( b.Height != ParentBlock.Height || b.TrueHeight != ParentBlock.TrueHeight )
            {
                throw new Exception("Heights do not match up! Cannot get western block");
            }
            return b.ChildBlocks[b.Width-1, Y];
        }

        public WorldBlock East(bool ForceChildBlockCreation = false)
        {
            if (ParentBlock == null)
            {
                return null;
            }
            if (X != ParentBlock.Width-1)
            {
                return ParentBlock.ChildBlocks[X + 1, Y];
            }
            if (ParentBlock.ParentBlock == null)
            {
                return null;
            }
            WorldBlock b = ParentBlock.East();
            if(b == null)
            {
                return null;
            }
            if (b.ChildBlocks == null)
            {
                if (!ForceChildBlockCreation)
                {
                    return null;
                }
                else
                {
                    b.InitializeChildBlocks();
                }
            }
            if (b.Height != ParentBlock.Height || b.TrueHeight != ParentBlock.TrueHeight)
            {
                throw new Exception("Heights do not match up! Cannot get eastern block");
            }
            return b.ChildBlocks[0, Y];
        }

        public WorldBlock[] SurroundingBlocks(bool ForceSubblockCreation=false)
        {
            WorldBlock[] surrounding = new WorldBlock[4];
            surrounding[0] = North(ForceSubblockCreation);
            surrounding[1] = South(ForceSubblockCreation);
            surrounding[2] = East(ForceSubblockCreation);
            surrounding[3] = West(ForceSubblockCreation);
            return surrounding;
        }

        public List<WorldBlock> SurroundingBlocksAsList(bool ForceSubblockCreation=false)
        {
            return SurroundingBlocks(ForceSubblockCreation).Where(sb => sb != null).ToList();
        }

        /// <summary>
        /// Returns this block as a rectangle using the X, Y, Width, and Height values of this block.
        /// </summary>
        /// <returns>A rectangle representing this block</returns>
        public Rectangle AsRectangle()
        {
            return new Rectangle(TrueX, TrueY, TrueWidth, TrueHeight);
        }

        /// <summary>
        /// Returns this block as a rectangle scaled by the provided factors.
        /// </summary>
        /// <param name="widthScalar">Horizontal scalar</param>
        /// <param name="heightScalar">Vertical scalar</param>
        /// <returns>A rectangle representing this block</returns>
        public Rectangle AsRectangle(double widthScalar, double heightScalar)
        {
            return new Rectangle((int)(TrueX * widthScalar), (int)(TrueY * heightScalar), (int)(TrueWidth * widthScalar), (int)(TrueHeight * heightScalar));
            //return new Rectangle((int)Math.Round(X * widthScalar, MidpointRounding.AwayFromZero), (int)Math.Round(Y * heightScalar, MidpointRounding.AwayFromZero), (int)Math.Round(Width * widthScalar, MidpointRounding.AwayFromZero), (int)Math.Round(Height * heightScalar, MidpointRounding.AwayFromZero));
        }

        public Rectangle AsRectangle(Rectangle OutputRectangle)
        {
            return AsRectangle(((double)OutputRectangle.Width) / ((double)SimEngine.World.WorldBlock.TrueWidth), ((double)OutputRectangle.Height) / ((double)SimEngine.World.WorldBlock.TrueHeight));
        }

        public Rectangle AsRectangle(double widthScalar, double heightScalar, Rectangle InputRectangle)
        {                     
            Point rectangleStartingPoint = ProjectPoint(new Point(TrueX, TrueY),InputRectangle,widthScalar,heightScalar);
            Point rectangleEndingPoint = ProjectPoint(new Point(TrueX+TrueWidth, TrueY+TrueHeight),InputRectangle,widthScalar,heightScalar);
            Size size = new Size(rectangleEndingPoint.X-rectangleStartingPoint.X, rectangleEndingPoint.Y-rectangleStartingPoint.Y);
            return new Rectangle(rectangleStartingPoint, size);
        }

        private Point ProjectPoint(Point Point, Rectangle StartingRectangle, double widthScalar, double heightScalar)
        {            
            int X = (int)((Point.X - StartingRectangle.X) * widthScalar);
            int Y = (int)((Point.Y - StartingRectangle.Y) * heightScalar);
            return new Point(X, Y);
        }
        
        public WorldBlock ChildBlockAtPoint(Point Point, Rectangle DisplayRectangle)
        {
            int x = Point.X;
            int y = Point.Y;

            double xDivisor = ((double)(DisplayRectangle.Width)) / (double)Width;
            double yDivisor = ((double)(DisplayRectangle.Height)) / (double)Height;

            int outputX = (int)(x / xDivisor);
            int outputY = (int)(y / yDivisor);

            return ChildBlocks[outputX, outputY];
            
        }

        public List<WorldBlock> ChildBlocksAsList(bool IncludeAllLevels=false)
        {
            List<WorldBlock> children = new List<WorldBlock>();
            if(ChildBlocks == null)
                return children;
            for (int i = 0; i < Width; i++)
            {
                for (int j = 0; j < Height; j++)
                {
                    children.Add(ChildBlocks[i, j]);
                    if (IncludeAllLevels) children.AddRange(ChildBlocks[i, j].ChildBlocksAsList(true));
                }
            }
            return children;
        }
    }
    /// <summary>
    /// Information about the status of this block. The fields that decide what a block is are properties so that, when a
    /// generation log is recording (<see cref="Diagnostics.GenerationLog"/>), every change to them is logged against the
    /// block that owns the status.
    /// </summary>
    public class WorldBlockStatus
    {
        private Continent continent;
        private Ocean ocean;
        private Sea sea;
        private Region region;
        private Subregion subregion;
        private Terrain terrain;
        private double? hydration, elevation, temperature, moisture;
        private WorldBlockWaterStatus waterStatus;
        private TectonicPlate plate;
        private Features.GeographicFeature lake;

        /// <summary>
        /// The block this status belongs to (set when it is assigned to <see cref="WorldBlock.Status"/>), or null for a
        /// status not attached to a block yet.
        /// </summary>
        internal WorldBlock Owner;

        // The log recording changes to the owner, if any. Checked before anything is boxed, so a world with no log pays
        // only for the lookup.
        private Diagnostics.GenerationLog Log { get { return Owner?.SimEngine?.Log; } }

        /// <summary>
        /// Continent in which this block resides.
        /// </summary>
        public Continent Continent
        {
            get { return continent; }
            set { var log = Log; if (log != null && continent != value) log.StatusChanged(Owner, "Continent", continent, value); continent = value; }
        }

        public Ocean Ocean
        {
            get { return ocean; }
            set { var log = Log; if (log != null && ocean != value) log.StatusChanged(Owner, "Ocean", ocean, value); ocean = value; }
        }

        public Sea Sea
        {
            get { return sea; }
            set { var log = Log; if (log != null && sea != value) log.StatusChanged(Owner, "Sea", sea, value); sea = value; }
        }

        public Region Region
        {
            get { return region; }
            set { var log = Log; if (log != null && region != value) log.StatusChanged(Owner, "Region", region, value); region = value; }
        }

        /// <summary>
        /// The subregion of its region this block lies in, for blocks 100 km across or smaller (see
        /// <see cref="World.SubregionAt"/>, which works them out when first needed). Null for water, top-level blocks, and
        /// blocks whose region has not been divided yet.
        /// </summary>
        public Subregion Subregion
        {
            get { return subregion; }
            set { var log = Log; if (log != null && subregion != value) log.StatusChanged(Owner, "Subregion", subregion, value); subregion = value; }
        }

        public Terrain Terrain
        {
            get { return terrain; }
            set { var log = Log; if (log != null && terrain != value) log.StatusChanged(Owner, "Terrain", terrain, value); terrain = value; }
        }

        public bool RegionBoundariesHaveBeenSmoothed;

        /// <summary>
        /// How much water the ground holds, for generators that model it (null for those that don't): rain plus what rivers
        /// and lakes bring, from 0 (the driest) to 1. It decides wetlands and tree cover.
        /// </summary>
        public double? Hydration
        {
            get { return hydration; }
            set { var log = Log; if (log != null && hydration != value) log.StatusChanged(Owner, "Hydration", hydration, value); hydration = value; }
        }

        /// <summary>
        /// Height of this block relative to sea level, for generators that model elevation (null for those that don't).
        /// 0 is sea level, positive values are land up to 1 at the highest point, and negative values are water down to
        /// -1 at the deepest point.
        /// </summary>
        public double? Elevation
        {
            get { return elevation; }
            set { var log = Log; if (log != null && elevation != value) log.StatusChanged(Owner, "Elevation", elevation, value); elevation = value; }
        }

        /// <summary>
        /// Climate of this block for generators that model it (null for those that don't): 0 is the coldest and 1 the
        /// hottest. Use <see cref="Terrains.ClimateScale"/> to turn it into a named class.
        /// </summary>
        public double? Temperature
        {
            get { return temperature; }
            set { var log = Log; if (log != null && temperature != value) log.StatusChanged(Owner, "Temperature", temperature, value); temperature = value; }
        }

        /// <summary>
        /// Wetness of this block for generators that model climate (null for those that don't): 0 is the driest land
        /// in the world and 1 the wettest. Use <see cref="Terrains.ClimateScale"/> to turn it into a named class.
        /// </summary>
        public double? Moisture
        {
            get { return moisture; }
            set { var log = Log; if (log != null && moisture != value) log.StatusChanged(Owner, "Moisture", moisture, value); moisture = value; }
        }

        public WorldBlockWaterStatus WaterStatus
        {
            get { return waterStatus; }
            set { var log = Log; if (log != null && waterStatus != value) log.StatusChanged(Owner, "WaterStatus", waterStatus, value); waterStatus = value; }
        }

        /// <summary>
        /// The tectonic plate this block lies on, for generators that model plates (null for those that don't).
        /// </summary>
        public TectonicPlate Plate
        {
            get { return plate; }
            set { var log = Log; if (log != null && plate != value) log.StatusChanged(Owner, "Plate", plate, value); plate = value; }
        }

        /// <summary>
        /// For lake water (water that belongs to no ocean or sea), the lake it is part of; otherwise null.
        /// </summary>
        public Features.GeographicFeature Lake
        {
            get { return lake; }
            set { var log = Log; if (log != null && lake != value) log.StatusChanged(Owner, "Lake", lake, value); lake = value; }
        }

        /// <summary>
        /// Returns a copy of this status, not yet attached to any block (so making it logs nothing: a child's status starts
        /// as a copy of its parent's).
        /// </summary>
        /// <returns>Copy of this status</returns>
        public WorldBlockStatus Copy()
        {
            return new WorldBlockStatus
            {
                continent = this.continent,
                ocean = this.ocean,
                sea = this.sea,
                region = this.region,
                subregion = this.subregion,
                terrain = this.terrain,
                waterStatus = this.waterStatus,
                elevation = this.elevation,
                temperature = this.temperature,
                moisture = this.moisture,
                hydration = this.hydration,
                plate = this.plate,
                lake = this.lake,
                RegionBoundariesHaveBeenSmoothed = false
            };
        }
    }

    /// <summary>
    /// Is this on or near a major body of water?
    /// </summary>
    public enum WorldBlockWaterStatus
    {
        Land, Water, Coastline
    }    

}
