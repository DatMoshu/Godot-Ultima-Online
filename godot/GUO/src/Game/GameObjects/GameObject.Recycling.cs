// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): the per-object half of Map.MapObjectRecycler, adapted
// from ModernUO Client (modernuo/ModernUO-Client, branch
// poc/modern-client-clean at c9680088, BSD-2-Clause, Copyright (c) 2025,
// andreakarasho; see docs/upstream/LICENSE-ModernUO-Client-BSD-2).

using GUO.Compat;
using GUO.Renderer;

namespace GUO.Game.GameObjects
{
    /// <summary>
    /// A map object kept across frames. Land and statics are reused for other
    /// tiles once their chunk is evicted, so a reference alone may come to
    /// mean another tile; this remembers which use of the object was kept.
    /// </summary>
    internal readonly struct MapObjectRef
    {
        private readonly GameObject _object;
        private readonly uint _incarnation;

        internal MapObjectRef(GameObject obj)
        {
            _object = obj;
            _incarnation = obj?.Incarnation ?? 0;
        }

        /// <summary>The object that was kept, destroyed or not; null once it stands for another tile.</summary>
        internal GameObject Object => _object != null && _object.Incarnation == _incarnation ? _object : null;
    }

    internal abstract partial class GameObject
    {
        /// <summary>Made by Chunk.Load. Nothing else is ever reused: probes and tools keep the statics they make.</summary>
        internal bool FromMap;

        /// <summary>Retired by Chunk.Destroy and not handed out again yet.</summary>
        internal bool InRecycler;

        /// <summary>Goes up each time the object is reused for another tile.</summary>
        internal uint Incarnation;

        /// <summary>
        /// Puts every instance field back to the constructor's value, except
        /// World, which never changes, and <see cref="Incarnation"/>, which
        /// goes up. A new field on this class, its bases, Land or Static has
        /// to be reset here: BatcherProbe.MapRecycler.cs fails until it is.
        /// </summary>
        internal virtual void ResetForReuse()
        {
            // LinkedObject
            Previous = null;
            Next = null;
            Items = null;
            // BaseGameObject. These two shift RealScreenPosition, so they go first.
            SetBoatPresentation(Point.Zero);
#if GUO_LABS
            SetHarborPixels(0);
#endif
            RealScreenPosition = Point.Zero;
            // GameObject.cs
            IsDestroyed = false;
            IsPositionChanged = false;
            TextContainer = null;
            _averageOverTime = null;
            FoliageIndex = -1;
            Graphic = 0;
            Hue = 0;
            Offset = Vector3.Zero;
            PriorityZ = 0;
            TNext = null;
            TPrevious = null;
            X = 0;
            Y = 0;
            Z = 0;
            // The revision matters: Create themes an object while it still
            // stands at 0,0, and ResolveTheme corrects that on first draw only
            // when the object has not seen the current revision.
            ThemedVariant = null;
            _themeRevision = 0;
            _tileChunk = null;
            _tileCell = 0;
            // Views/View.cs
            AlphaHue = 0;
            AllowedToDraw = true;
            InChunkMesh = false;
            MeshSpriteIndex = -1;
            ObjectHandlesStatus = ObjectHandlesStatus.NONE;
            FrameInfo = Rectangle.Empty;
            IsFlipped = false;
            // This file
            FromMap = false;
            InRecycler = false;
            Incarnation++;
        }

        /// <summary>In no tile list, so nothing the map walks can still reach it.</summary>
        internal bool IsUnlinked => TNext == null && TPrevious == null && _tileChunk == null;
    }

    internal sealed partial class Land
    {
        /// <summary>A plain new Land, for MapObjectRecycler's own checks.</summary>
        internal static Land NewForCheck(World world) => new(world);

        internal override void ResetForReuse()
        {
            base.ResetForReuse();
            AverageZ = 0;
            IsStretched = false;
            MinZ = 0;
            NormalTop = NormalRight = NormalLeft = NormalBottom = Vector3.Zero;
            OriginalGraphic = 0;
            YOffsets = default;
            CoverStamp = 0;
        }
    }

    internal sealed partial class Static
    {
        internal override void ResetForReuse()
        {
            base.ResetForReuse();
            OriginalGraphic = 0;
            IsVegetation = false;
            Index = 0;
            _canBeTransparent = 0;
        }
    }
}
