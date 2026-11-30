using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

using LoreGen.Diagnostics;
using LoreGen.Lang;
using LoreGen.WorldGen;
using LoreGen.WorldGen.Generators;

namespace LoreGen.Simulation
{
    /// <summary>
    /// Everything needed to generate a particular world again: the seed, the generator and its version, the generator
    /// settings, how places are named, and hashes of the data files the world was made from. Saved as a small JSON
    /// document (see <see cref="ToJson"/>), so a world can be shared, kept with a bug report, or regenerated later and
    /// come out exactly the same.
    ///
    /// A config also says how the world was being logged (<see cref="LogLevel"/>, <see cref="LogFocus"/>,
    /// <see cref="TracedBlock"/>). That never changes the world, but means a config taken from a traced world gives the
    /// same traced log again.
    ///
    /// Before generating from a config, <see cref="Check"/> says whether this build of LoreGen can make the world and
    /// whether it will be the same world: a different generator version or different data files still give a world, just
    /// not the one the config was saved from. <see cref="SimEngine.FromConfig"/> refuses those unless asked not to.
    ///
    /// Generation logs and block reports carry the config of their world, so <see cref="Parse"/> also accepts either of
    /// those, which regenerates the world a log or report was made from.
    /// </summary>
    public class WorldConfig
    {
        /// <summary>The "type" every config document has.</summary>
        public const string TypeName = "loregen-world-config";

        /// <summary>The layout of config documents this build writes. Documents with a higher number cannot be read.</summary>
        public const int CurrentFormat = 1;

        /// <summary>The layout this config was read from (<see cref="CurrentFormat"/> for a new one).</summary>
        public int Format = CurrentFormat;

        /// <summary>The LoreGen version that saved the config. For information only: the generator version decides.</summary>
        public string LibraryVersion = SimEngine.Version;

        /// <summary>Seed of the engine's random number generator.</summary>
        public int Seed;

        /// <summary>Id of the world generator (see <see cref="IWorldGenerator.Id"/>).</summary>
        public string GeneratorId;

        /// <summary>
        /// Version of the generator that made the world (see <see cref="IWorldGenerator.Version"/>), or null if any
        /// version will do (for a config written by hand). A different version gives a different world from the same seed.
        /// </summary>
        public string GeneratorVersion;

        /// <summary>The generator settings, by name (only the ones given; the rest take the generator's defaults).</summary>
        public Dictionary<string, double> Settings = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        /// <summary>How places are named.</summary>
        public LanguageStyle LanguageStyle = LanguageStyle.Common;

        /// <summary>
        /// The data files the world was made from, with hashes of their contents (see <see cref="SimData.HashDataFile"/>).
        /// Empty if not known, in which case data files are not compared.
        /// </summary>
        public SortedDictionary<string, string> DataFiles = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>How much to log (see <see cref="SimEngineConfiguration.LogLevel"/>). Never changes the world.</summary>
        public LogLevel LogLevel = LogLevel.Off;

        /// <summary>The part of the world to log block-level events for, or null for all of it.</summary>
        public LogFocus LogFocus;

        /// <summary>
        /// Path of the block the log was traced around ("12,7/3,4"; see <see cref="GenerationLog.BlockPath"/>), or null.
        /// Tools that read a config make this block's detail after generating, so its sub-blocks are in the log too.
        /// </summary>
        public string TracedBlock;

        /// <summary>A free-text note, such as what looks wrong in this world. Kept but never used.</summary>
        public string Note;

        /// <summary>A config for the world an engine has generated, including the log settings it was made with.</summary>
        public static WorldConfig FromWorld(World world)
        {
            if (world == null) throw new ArgumentNullException("world");
            SimEngine engine = world.SimEngine;
            var config = new WorldConfig
            {
                Seed = engine.Rnd.Seed,
                GeneratorId = world.GeneratorId,
                GeneratorVersion = world.GeneratorVersion,
                LanguageStyle = world.LanguageStyle
            };
            if (world.GeneratorSettings != null)
                foreach (KeyValuePair<string, double> s in world.GeneratorSettings) config.Settings[s.Key] = s.Value;
            foreach (KeyValuePair<string, string> file in engine.SimData.DataFileHashes) config.DataFiles[file.Key] = file.Value;
            if (world.Log != null)
            {
                config.LogLevel = world.Log.Level;
                config.LogFocus = world.Log.Focus;
                config.TracedBlock = world.Log.TracedBlock;
            }
            return config;
        }

        /// <summary>
        /// Puts the config's values into an engine's configuration, ready to generate. The generator version becomes
        /// <see cref="SimEngineConfiguration.RequiredGeneratorVersion"/> (so generation fails rather than quietly making a
        /// different world) unless <paramref name="allowOtherGeneratorVersion"/> is true. The seed is set too, but an
        /// engine's random numbers are made when it is created, so prefer <see cref="SimEngine.FromConfig"/>.
        /// </summary>
        public void ApplyTo(SimEngineConfiguration configuration, bool allowOtherGeneratorVersion = false)
        {
            if (configuration == null) throw new ArgumentNullException("configuration");
            configuration.UsePresetSeed = true;
            configuration.PresetSeed = Seed;
            if (GeneratorId != null) configuration.GeneratorId = GeneratorId;
            configuration.RequiredGeneratorVersion = allowOtherGeneratorVersion ? null : GeneratorVersion;
            configuration.GeneratorSettings.Clear();
            foreach (KeyValuePair<string, double> s in Settings) configuration.GeneratorSettings[s.Key] = s.Value;
            configuration.LanguageStyle = LanguageStyle;
            configuration.LogLevel = LogLevel;
            configuration.LogFocus = LogFocus;
        }

        // ---- Checking ---------------------------------------------------------------------------

        /// <summary>
        /// Whether an engine can generate this config's world, and whether it would be the same world. Looks at the
        /// config's format, the generator and its version, the settings, and the data files. Runs no generation.
        /// </summary>
        public WorldConfigCheck Check(SimEngine engine)
        {
            if (engine == null) throw new ArgumentNullException("engine");
            var check = new WorldConfigCheck();

            if (Format > CurrentFormat)
                check.AddProblem("The config was saved in format " + Format + " by a newer LoreGen (" + LibraryVersion + "); this build reads format " + CurrentFormat + " or older.");

            IWorldGenerator generator = null;
            if (string.IsNullOrWhiteSpace(GeneratorId))
                check.AddProblem("The config does not name a world generator.");
            else if (!engine.Generators.Contains(GeneratorId))
                check.AddProblem("This build has no world generator '" + GeneratorId + "'. Available: " + string.Join(", ", engine.Generators.Ids) + ".");
            else
                generator = engine.Generators.Get(GeneratorId);

            if (generator != null)
            {
                check.GeneratorVersionHere = generator.Version;
                if (GeneratorVersion == null)
                    check.AddNote("The config does not say which version of '" + generator.Id + "' made the world, so it is generated with version " + generator.Version + ".");
                else if (GeneratorVersion != generator.Version)
                    check.AddDifference("The world was made with " + generator.DisplayName + " version " + GeneratorVersion + ", but this build has version " + generator.Version +
                        ". The seed and settings will give a different world.");

                IReadOnlyList<GeneratorOption> options = generator.GetOptions(engine.SimData);
                foreach (KeyValuePair<string, double> s in Settings.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
                {
                    GeneratorOption option = options.FirstOrDefault(o => string.Equals(o.Key, s.Key, StringComparison.OrdinalIgnoreCase));
                    if (option == null)
                        check.AddProblem(options.Count == 0
                            ? generator.DisplayName + " has no settings, but the config sets '" + s.Key + "'."
                            : generator.DisplayName + " has no setting '" + s.Key + "'. Its settings are: " + string.Join(", ", options.Select(o => o.Key)) + ".");
                    else if (double.IsNaN(s.Value) || s.Value < option.Minimum || s.Value > option.Maximum)
                        check.AddProblem("Setting '" + s.Key + "' is " + s.Value.ToString(CultureInfo.InvariantCulture) + ", outside its range of " +
                            option.Minimum.ToString(CultureInfo.InvariantCulture) + " to " + option.Maximum.ToString(CultureInfo.InvariantCulture) + ".");
                }
            }

            if (Format <= CurrentFormat)
            {
                foreach (KeyValuePair<string, string> file in DataFiles)
                {
                    string hashHere;
                    // Only names of files in the data folder: a config must not make the engine read anything else
                    if (file.Key.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || file.Key.Contains("..")) hashHere = null;
                    else try { hashHere = engine.SimData.HashDataFile(file.Key); }
                    catch (FileNotFoundException) { hashHere = null; }
                    catch (ArgumentException) { hashHere = null; } // a file name that is not a valid path
                    if (hashHere == null)
                        check.AddDifference("The world was made using data file '" + file.Key + "', which this build does not have.");
                    else if (!string.Equals(hashHere, file.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        check.DifferentDataFiles.Add(file.Key);
                        check.AddDifference("Data file '" + file.Key + "' is not the same as the one the world was made with, so the world may differ.");
                    }
                }
            }

            if (LibraryVersion != null && LibraryVersion != SimEngine.Version && check.Reproducible)
                check.AddNote("Saved by LoreGen " + LibraryVersion + " (this is " + SimEngine.Version + "); the generator and data are unchanged, so it is the same world.");
            return check;
        }

        // ---- Writing ----------------------------------------------------------------------------

        /// <summary>The config as an indented JSON document, the format <see cref="Parse"/> reads.</summary>
        public string ToJson()
        {
            using (var stream = new MemoryStream())
            {
                using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                    WriteTo(json);
                return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
            }
        }

        /// <summary>Writes the config as one JSON object (also used inside generation logs and block reports).</summary>
        public void WriteTo(Utf8JsonWriter json)
        {
            json.WriteStartObject();
            json.WriteString("type", TypeName);
            json.WriteNumber("format", Format > CurrentFormat ? Format : CurrentFormat);
            json.WriteString("loregen", LibraryVersion ?? SimEngine.Version);
            json.WriteNumber("seed", Seed);
            json.WriteStartObject("generator");
            json.WriteString("id", GeneratorId);
            if (GeneratorVersion != null) json.WriteString("version", GeneratorVersion);
            else json.WriteNull("version");
            json.WriteEndObject();
            json.WriteString("languageStyle", LanguageStyle.ToString());
            json.WriteStartObject("settings");
            foreach (KeyValuePair<string, double> s in Settings.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
                json.WriteNumber(s.Key, s.Value); // written so it reads back exactly
            json.WriteEndObject();
            if (DataFiles.Count > 0)
            {
                json.WriteStartObject("dataFiles");
                foreach (KeyValuePair<string, string> file in DataFiles) json.WriteString(file.Key, file.Value);
                json.WriteEndObject();
            }
            if (LogLevel != LogLevel.Off || TracedBlock != null)
            {
                json.WriteStartObject("log");
                json.WriteString("level", LogLevel.ToString());
                if (LogFocus != null)
                {
                    json.WriteStartObject("focus");
                    json.WriteNumber("x", LogFocus.X);
                    json.WriteNumber("y", LogFocus.Y);
                    json.WriteNumber("width", LogFocus.Width);
                    json.WriteNumber("height", LogFocus.Height);
                    json.WriteEndObject();
                }
                if (TracedBlock != null) json.WriteString("tracedBlock", TracedBlock);
                json.WriteEndObject();
            }
            if (!string.IsNullOrEmpty(Note)) json.WriteString("note", Note);
            json.WriteEndObject();
        }

        // ---- Reading ----------------------------------------------------------------------------

        /// <summary>
        /// Reads a config from text: a config document, a generation log (JSON Lines; its first line carries the config)
        /// or a block report. Only values that affect generation are required (seed and generator id).
        /// </summary>
        /// <exception cref="WorldConfigException">The text is not any of those, or a value is malformed</exception>
        public static WorldConfig Parse(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            text = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
            if (text.Length == 0) throw new WorldConfigException("The file is empty.");

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            }
            catch (JsonException wholeError)
            {
                // A generation log is one JSON object per line; its header line holds the config
                int newline = text.IndexOf('\n');
                if (newline < 0) throw new WorldConfigException("The file is not valid JSON: " + wholeError.Message);
                try { document = JsonDocument.Parse(text.Substring(0, newline)); }
                catch (JsonException) { throw new WorldConfigException("The file is not valid JSON: " + wholeError.Message); }
            }
            using (document) return FromJson(document.RootElement);
        }

        /// <summary>
        /// Reads a config from a stream, reading only the first line when that is a whole JSON object (as in a generation
        /// log, which can be very large).
        /// </summary>
        public static WorldConfig Parse(TextReader reader)
        {
            if (reader == null) throw new ArgumentNullException("reader");
            string first = reader.ReadLine();
            if (first == null) throw new WorldConfigException("The file is empty.");
            string trimmed = first.Trim().TrimStart('﻿');
            if (trimmed.StartsWith("{") && trimmed.EndsWith("}"))
            {
                try
                {
                    using (JsonDocument document = JsonDocument.Parse(trimmed)) return FromJson(document.RootElement);
                }
                catch (JsonException) { } // a single line that is not a whole object: read everything
            }
            return Parse(first + "\n" + reader.ReadToEnd());
        }

        /// <summary>Reads a config from a file (see <see cref="Parse(string)"/>).</summary>
        public static WorldConfig Load(string path)
        {
            using (var reader = new StreamReader(path, Encoding.UTF8, true)) return Parse(reader);
        }

        /// <summary>Saves the config as JSON.</summary>
        public void Save(string path)
        {
            File.WriteAllText(path, ToJson(), new UTF8Encoding(false));
        }

        private static WorldConfig FromJson(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) throw new WorldConfigException("The file is not a LoreGen world config (expected a JSON object).");
            string type = root.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (type != TypeName)
            {
                // A generation log header or a block report: the config is inside
                if (root.TryGetProperty("config", out JsonElement inner) && inner.ValueKind == JsonValueKind.Object) return FromJson(inner);
                throw new WorldConfigException(type == null
                    ? "The file is not a LoreGen world config, generation log or block report."
                    : "The file is a '" + type + "' without a world config in it" + (type == "header" ? " (the log was made by an older LoreGen, or before its world was finished)." : "."));
            }

            var config = new WorldConfig();
            config.Format = root.TryGetProperty("format", out JsonElement format) ? ReadInt(format, "format") : 1;
            if (config.Format > CurrentFormat)
            {
                // Read no further than needed to say so: a newer layout may mean anything
                config.LibraryVersion = root.TryGetProperty("loregen", out JsonElement newer) && newer.ValueKind == JsonValueKind.String ? newer.GetString() : "?";
                config.GeneratorId = TryReadGenerator(root, out string newerVersion);
                config.GeneratorVersion = newerVersion;
                return config;
            }
            config.LibraryVersion = root.TryGetProperty("loregen", out JsonElement library) && library.ValueKind == JsonValueKind.String ? library.GetString() : null;

            if (!root.TryGetProperty("seed", out JsonElement seed)) throw new WorldConfigException("The config has no 'seed'.");
            config.Seed = ReadInt(seed, "seed");

            config.GeneratorId = TryReadGenerator(root, out string generatorVersion);
            config.GeneratorVersion = generatorVersion;
            if (string.IsNullOrWhiteSpace(config.GeneratorId)) throw new WorldConfigException("The config has no 'generator' id.");

            if (root.TryGetProperty("languageStyle", out JsonElement style) && style.ValueKind != JsonValueKind.Null)
            {
                if (style.ValueKind != JsonValueKind.String || !Enum.TryParse(style.GetString(), true, out LanguageStyle parsedStyle) || !Enum.IsDefined(typeof(LanguageStyle), parsedStyle))
                    throw new WorldConfigException("'languageStyle' must be one of: " + string.Join(", ", Enum.GetNames(typeof(LanguageStyle))) + ".");
                config.LanguageStyle = parsedStyle;
            }

            if (root.TryGetProperty("settings", out JsonElement settings) && settings.ValueKind != JsonValueKind.Null)
            {
                if (settings.ValueKind != JsonValueKind.Object) throw new WorldConfigException("'settings' must be an object of names and numbers.");
                foreach (JsonProperty s in settings.EnumerateObject())
                {
                    if (s.Value.ValueKind == JsonValueKind.True) config.Settings[s.Name] = 1;
                    else if (s.Value.ValueKind == JsonValueKind.False) config.Settings[s.Name] = 0;
                    else if (s.Value.ValueKind == JsonValueKind.Number) config.Settings[s.Name] = s.Value.GetDouble();
                    else throw new WorldConfigException("Setting '" + s.Name + "' must be a number.");
                }
            }

            if (root.TryGetProperty("dataFiles", out JsonElement files) && files.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty file in files.EnumerateObject())
                    if (file.Value.ValueKind == JsonValueKind.String) config.DataFiles[file.Name] = file.Value.GetString();

            if (root.TryGetProperty("log", out JsonElement log) && log.ValueKind == JsonValueKind.Object)
            {
                if (log.TryGetProperty("level", out JsonElement level) && level.ValueKind == JsonValueKind.String)
                {
                    if (!Enum.TryParse(level.GetString(), true, out LogLevel parsedLevel) || !Enum.IsDefined(typeof(LogLevel), parsedLevel))
                        throw new WorldConfigException("'log.level' must be one of: " + string.Join(", ", Enum.GetNames(typeof(LogLevel))) + ".");
                    config.LogLevel = parsedLevel;
                }
                if (log.TryGetProperty("focus", out JsonElement focus) && focus.ValueKind == JsonValueKind.Object)
                {
                    int Get(string name) => focus.TryGetProperty(name, out JsonElement v) ? ReadInt(v, "log.focus." + name) : throw new WorldConfigException("'log.focus' needs x, y, width and height.");
                    int w = Get("width"), h = Get("height");
                    if (w <= 0 || h <= 0) throw new WorldConfigException("'log.focus' must have a positive width and height.");
                    config.LogFocus = new LogFocus(Get("x"), Get("y"), w, h);
                }
                if (log.TryGetProperty("tracedBlock", out JsonElement traced) && traced.ValueKind == JsonValueKind.String)
                    config.TracedBlock = traced.GetString();
            }

            if (root.TryGetProperty("note", out JsonElement note) && note.ValueKind == JsonValueKind.String) config.Note = note.GetString();
            return config;
        }

        // "generator": { "id": "tectonic", "version": "11" }, or just "generator": "tectonic" in a hand-written config
        private static string TryReadGenerator(JsonElement root, out string version)
        {
            version = null;
            if (!root.TryGetProperty("generator", out JsonElement generator)) return null;
            if (generator.ValueKind == JsonValueKind.String) return generator.GetString();
            if (generator.ValueKind != JsonValueKind.Object) throw new WorldConfigException("'generator' must be an object with an 'id' and a 'version'.");
            if (generator.TryGetProperty("version", out JsonElement v))
            {
                if (v.ValueKind == JsonValueKind.String) version = v.GetString();
                else if (v.ValueKind == JsonValueKind.Number) version = v.GetRawText();
                else if (v.ValueKind != JsonValueKind.Null) throw new WorldConfigException("'generator.version' must be a string.");
            }
            return generator.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
        }

        private static int ReadInt(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int result)) return result;
            throw new WorldConfigException("'" + name + "' must be a whole number.");
        }
    }

    /// <summary>
    /// The result of <see cref="WorldConfig.Check"/>: whether a config's world can be generated here, and whether it
    /// will be the same world as the one the config was saved from.
    /// </summary>
    public class WorldConfigCheck
    {
        /// <summary>Reasons the world cannot be generated at all (an unknown generator or setting, a newer format).</summary>
        public List<string> Problems { get; } = new List<string>();

        /// <summary>Reasons a world can be made but will not be the same one (another generator version, other data).</summary>
        public List<string> Differences { get; } = new List<string>();

        /// <summary>Things worth knowing that change nothing.</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>Data files whose contents differ from the ones the world was made with.</summary>
        public List<string> DifferentDataFiles { get; } = new List<string>();

        /// <summary>The version of the config's generator in this build, or null if there is no such generator.</summary>
        public string GeneratorVersionHere { get; internal set; }

        /// <summary>True if a world can be generated from the config.</summary>
        public bool CanGenerate
        {
            get { return Problems.Count == 0; }
        }

        /// <summary>True if the world generated will be the very world the config was saved from.</summary>
        public bool Reproducible
        {
            get { return Problems.Count == 0 && Differences.Count == 0; }
        }

        /// <summary>Every problem, difference and note, one per line.</summary>
        public override string ToString()
        {
            return string.Join("\n", Problems.Concat(Differences).Concat(Notes));
        }

        internal void AddProblem(string message) { Problems.Add(message); }
        internal void AddDifference(string message) { Differences.Add(message); }
        internal void AddNote(string message) { Notes.Add(message); }
    }

    /// <summary>A world config could not be read, or cannot be used to generate its world.</summary>
    public class WorldConfigException : Exception
    {
        /// <summary>The check that refused the config, if it was refused by <see cref="SimEngine.FromConfig"/>.</summary>
        public WorldConfigCheck Check { get; private set; }

        public WorldConfigException(string message) : base(message) { }

        public WorldConfigException(string message, WorldConfigCheck check) : base(message) { Check = check; }
    }
}
