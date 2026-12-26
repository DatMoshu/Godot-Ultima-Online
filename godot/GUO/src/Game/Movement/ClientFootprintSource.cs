// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.IO;
using GUO.Configuration;
using GUO.Utility.Logging;
using Uohd.World;
using Uohd.WorldModels;

namespace GUO.Game.Movement
{
    /// <summary>
    ///     PORT DEVIATION (GUO): footprints for the shared sub-tile walker (Uohd.WorldModels.IFootprintSource):
    ///     the Shapes collision masks embedded in GUO.dll (src/Game/Shapes, copied from UltimateProtocol)
    ///     and, when present, the 3D world/prop collision models of models.bin. Rows are borrowed
    ///     from the loaded Shapes table, never allocated per query.
    /// </summary>
    /// <remarks>
    ///     Only UOHD movement calls <see cref="Ensure" />: a stock session never parses the shapes or
    ///     opens models.bin. A missing or corrupt models.bin falls back to Shapes footprints alone, and
    ///     missing embedded shapes leave every footprint empty (whole-tile rules only).
    /// </remarks>
    internal readonly struct ClientFootprintSource : IFootprintSource
    {
        internal const string ShapesResource = "uohd/shapes.jsonl";
        internal const string OverridesResource = "uohd/shapes.overrides.jsonl";

        public int WalkOverhangTiles => WorldModelCollision.WalkOverhangTiles;

        public bool ModelsLoaded => WorldModelCollision.Loaded;

        public bool TryGetModel(int graphic, out CompiledWorldModel model) => WorldModelCollision.TryGetModel(graphic, out model);

        public uint[] GetCollisionRows(int graphic) => Shapes.Loaded ? Shapes.Rows(graphic, Shapes.Purpose.Collide) : null;

        private static bool _shapesAttempted;

        /// <summary>
        ///     Loads the embedded Shapes table once and resolves the models.bin search
        ///     (UOHD_WORLD_MODELS_DIRECTORY, else the UO data directory's world_models). A changed
        ///     search is attempted again; a failed attempt is logged once.
        /// </summary>
        public static void Ensure()
        {
            EnsureShapes();
            EnsureWorldModels();
        }

        internal static void EnsureShapes()
        {
            if (!_shapesAttempted)
            {
                _shapesAttempted = true;
                LoadEmbeddedShapes();
            }
        }

        internal static string ReadResource(string name)
        {
            using Stream stream = typeof(ClientFootprintSource).Assembly.GetManifestResourceStream(name);

            if (stream == null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);

            return reader.ReadToEnd();
        }

        private static void LoadEmbeddedShapes()
        {
            string generated = ReadResource(ShapesResource);

            if (generated == null)
            {
                Log.Warn("UOHD shapes are not embedded in this build; sub-tile collision uses whole tiles only.");

                return;
            }

            try
            {
                Shapes.LoadText(generated, ReadResource(OverridesResource));
            }
            catch (Exception e) when (e is FormatException || e is InvalidDataException || e is ArgumentException || e is InvalidOperationException)
            {
                Log.Warn($"UOHD shapes rejected; sub-tile collision uses whole tiles only: {e.Message}");
            }
        }

        private static string _lastEnvironment, _lastClientDirectory;
        private static bool _checked;

        private static void EnsureWorldModels()
        {
            string environment = Environment.GetEnvironmentVariable("UOHD_WORLD_MODELS_DIRECTORY");
            string clientDirectory = Settings.GlobalSettings?.UltimaOnlineDirectory;

            // Cheap per-step check: only a changed search goes through the shared loader.
            if (_checked && string.Equals(_lastEnvironment, environment, StringComparison.Ordinal) &&
                string.Equals(_lastClientDirectory, clientDirectory, StringComparison.Ordinal))
            {
                return;
            }

            _checked = true;
            _lastEnvironment = environment;
            _lastClientDirectory = clientDirectory;

            ModelSearch search = WorldModelLoader.Resolve(environment, clientDirectory, false, null);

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
