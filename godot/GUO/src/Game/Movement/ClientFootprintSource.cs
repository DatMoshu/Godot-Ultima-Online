// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.IO;
using GUO.Renderer.Uohd;
using GUO.Utility.Logging;
using Uohd.World;
using Uohd.WorldModels;

namespace GUO.Game.Movement
{
    /// <summary>
    ///     PORT DEVIATION (GUO): footprints for the shared sub-tile walker (Uohd.WorldModels.IFootprintSource):
    ///     the shard's Shapes collision masks (UohdAssets.Footprints/shapes.jsonl, which is made from UO art
    ///     and so never ships with GUO) and, only with GUO_UOHD_MODEL_COLLISION=1, the collision models of
    ///     models.bin. Rows are borrowed from the loaded Shapes table, never allocated per query.
    /// </summary>
    /// <remarks>
    ///     Only UOHD movement calls <see cref="Ensure" />: a stock session never parses the shapes or
    ///     opens models.bin. A missing or corrupt models.bin falls back to Shapes footprints alone, and
    ///     missing shapes leave every footprint empty (whole-tile rules only).
    /// </remarks>
    internal readonly struct ClientFootprintSource : IFootprintSource
    {
        internal const string ShapesFile = "shapes.jsonl", OverridesFile = "shapes.overrides.jsonl";
        private const string OverridesResource = "uohd/" + OverridesFile;

        public int WalkOverhangTiles => WorldModelCollision.WalkOverhangTiles;

        public bool ModelsLoaded => WorldModelCollision.Loaded;

        public bool TryGetModel(int graphic, out CompiledWorldModel model) => WorldModelCollision.TryGetModel(graphic, out model);

        public uint[] GetCollisionRows(int graphic) => Shapes.Loaded ? Shapes.Rows(graphic, Shapes.Purpose.Collide) : null;

        private static bool _shapesAttempted;

        /// <summary>
        ///     Loads the Shapes table once and, when the player asked for model collision, resolves the
        ///     models.bin search (UohdAssets.WorldModels). A changed search is attempted again; a failed
        ///     attempt is logged once.
        /// </summary>
        public static void Ensure()
        {
            EnsureShapes();
            if (UohdAssets.ModelCollision) EnsureWorldModels();
        }

        internal static void EnsureShapes()
        {
            if (!_shapesAttempted)
            {
                _shapesAttempted = true;
                LoadShapes();
            }
        }

        /// <summary>The hand-made fixes to the table that GUO carries, for a folder without its own.</summary>
        internal static Stream OwnOverrides() => typeof(ClientFootprintSource).Assembly.GetManifestResourceStream(OverridesResource);

        /// <summary>The generated table, or null. The hand-made fixes beside it, else the ones GUO carries.</summary>
        private static string ReadShapes(out string overrides)
        {
            overrides = null;
            string path = Path.Combine(UohdAssets.Footprints, ShapesFile);

            if (!File.Exists(path))
            {
                return null;
            }

            UohdAssets.CheckSize(path);
            string beside = Path.Combine(UohdAssets.Footprints, OverridesFile);

            if (File.Exists(beside))
            {
                UohdAssets.CheckSize(beside);
                overrides = File.ReadAllText(beside);
            }
            else
            {
                using Stream stream = OwnOverrides();
                using var reader = stream == null ? null : new StreamReader(stream);
                overrides = reader?.ReadToEnd();
            }

            return File.ReadAllText(path);
        }

        private static void LoadShapes()
        {
            try
            {
                string generated = ReadShapes(out string overrides);

                if (generated == null)
                {
                    // The 3D views ask for them too and do without. Only a UOHD shard's walk is poorer for it.
                    if (Network.NetClient.Socket?.PacketsTable?.UsesUohdProtocol == true)
                        Log.Warn($"No UOHD footprints in {UohdAssets.Footprints}; sub-tile collision uses whole tiles. Ask the shard for its shapes.jsonl.");

                    return;
                }

                Shapes.LoadText(generated, overrides);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException || e is InvalidDataException || e is ArgumentException || e is InvalidOperationException)
            {
                UohdAssets.Reject(UohdAssets.FootprintsName, $"using whole-tile collision. {e.Message}");
            }
        }

        private static string _lastFolder;

        private static void EnsureWorldModels()
        {
            string folder = UohdAssets.WorldModels;

            // Cheap per-step check: only a changed search goes through the shared loader.
            if (string.Equals(_lastFolder, folder, StringComparison.Ordinal))
            {
                return;
            }

            _lastFolder = folder;

            ModelSearch search = WorldModelLoader.Resolve(folder, null, false, null);

            if (!search.Ready)
            {
                return;
            }

            ModelLoadResult result = WorldModelCollision.Ensure(search);

            switch (result.Status)
            {
                case ModelLoadStatus.Loaded when result.Error == null && result.State.FromDisk:
                    Log.Info($"World model collision: loaded {WorldModelCollision.Count} graphics from {result.State.Path}");

                    break;

                case ModelLoadStatus.Corrupt:
                    Log.Warn($"World model collision: failed to load {result.State.Path}: {result.Error?.Message}");

                    break;
            }
        }
    }
}
