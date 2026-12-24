// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GUO.Game.Data;
using GUO.Renderer.Uohd.Skeletal;
using Matrix = System.Numerics.Matrix4x4;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    private readonly FlowingGarmentFit _flow = new(true, true, true, .020f);
    private readonly MountedClothFit _mountCloth = new();
    private readonly MountedFootwearFit _footwear = new();
    private TrouserCuffs _cuffs;
    private bool _hasCloak, _gatherLegs;
    private readonly ClothLayerFit _layers = new();
    private readonly List<ClothLayerFit.Surface> _torso = new(), _legs = new();
    private readonly List<(GltfModel, ushort, bool, int)> _seatedLayers = new();
    private Matrix? _shoulder;
    private bool _flowing, _riding, _mountFit;

    private static int ClothPass(Garment g) => (Layer)g.Layer switch
    {
        Layer.Shoes => 0,
        Layer.Cloak => 3,
        _ => FlowingGarmentFit.IsFlowingLayer(g.Layer) || ClothLayerFit.IsSash(g.Model, g.Layer) ? 2 : 1
    };

    private void BeginCloth(GltfModel body, byte action)
    {
        _torso.Clear();
        _legs.Clear();
        _seatedLayers.Clear();
        _shoulder = null;
        _footwear.Clear();
        if (_outfit.Count == 0) return;
        _hasCloak = _outfit.Exists(g => g.Layer == (int)Layer.Cloak);
        _cuffs = TrouserCuffs.ForBoots(_outfit.Find(g => g.Layer == (int)Layer.Shoes).Model, body.Skeleton);
        if (body.Skeleton.Index.TryGetValue("spine_03", out int spine) &&
            Matrix.Invert(body.Skeleton.RestGlobal[spine], out var inverse))
            _shoulder = inverse * _globals[spine];
        if (_sit > 0)
            foreach (var gear in _outfit)
                _seatedLayers.Add((gear.Model, gear.Hue, gear.Partial, gear.Layer));
        _gatherLegs = !_atHelm && _sit > 0 && _outfit.Exists(g => GarmentCoverage.IsFlowingCover(g.Layer) &&
            System.Linq.Enumerable.Any(g.Model.Meshes, SeatedLegFit.SurroundsLegs));
        _flowing = !_riding && !Resting && _outfit.Exists(g => FlowingGarmentFit.IsFlowingLayer(g.Layer))
            && _flow.Begin(body.Skeleton, _globals, 0, null, true, action is 2 or 3);
    }

    private void FitCloth(GltfModel body, CpuSkinnedMesh mesh, Garment gear, byte action, float frame)
    {
        int layer = gear.Layer;
        bool robe = ClothLayerFit.IsRobe(gear.Model, layer);
        if (_riding && layer == (int)Layer.Shoes)
            _footwear.AddSurface(_positions, mesh.Indices, mesh.Culled, mesh.Positions);
        if (layer == (int)Layer.Pants && _footwear.HasSurface)
            _footwear.Fit(_positions, _directions, mesh.Positions);
        if (_gatherLegs && (Layer)layer is Layer.Pants or Layer.Legs or Layer.Shoes)
            SeatedLegFit.Gather(body.Skeleton, _globals, _seatLift, mesh.Positions, _positions, mesh.VertexCount, _sit / 16f, null);
        bool drape = _sit > 0 && !_atHelm && GarmentCoverage.IsFlowingCover(layer);
        if (_sit > 0 && mesh.SeatedCloth is { } seated && seated.Matches(body.SourceDigest.Value, layer, mesh))
            seated.Apply(_sit, _positions, _directions, mesh.Indices, mesh.VertexCount, _seatedLayers);
        else if (!drape && _lie == 0)
        {
            CloakBillow? motion = null;
            if (layer == (int)Layer.Cloak && !mesh.CloakBakedMotion && CloakBillow.Applies(action, _riding))
            {
                int count = body.Clips[action].FrameCount;
                motion = CloakBillow.UsesWearerMotion(action, _riding)
                    ? new CloakBillow(CloakMotion.Sample(action, frame, count), _riding, _shoulder)
                    : new CloakBillow(frame, count, _riding, action == 2, _shoulder);
            }
            if (_mountFit && MountedClothFit.IsApron(gear.Model)) _mountCloth.FitApron(mesh, _positions);
            else if (_mountFit && MountedClothFit.IsGarment(gear.Model, out bool cloak))
                _mountCloth.FitMesh(mesh, _positions, _directions, cloak, motion);
            else if (_flowing && _flow.Accepts(mesh, layer)) _flow.Fit(mesh, _positions, _directions, layer);
            else if (robe && _legs.Count > 0)
                _layers.FitRobe(_positions, _directions, mesh.Positions, mesh.Indices, CollectionsMarshal.AsSpan(_legs));
            else motion?.FitMesh(mesh, _positions, _directions);
            if (robe && _hasCloak && _shoulder is Matrix shoulder)
                ClothLayerFit.FoldHood(_positions, mesh.Positions, shoulder);
            if (_torso.Count > 0 && layer == (int)Layer.Cloak)
                _layers.FitCloak(_positions, _directions, mesh.Positions, mesh.Indices, CollectionsMarshal.AsSpan(_torso), _shoulder);
            if (_torso.Count > 0 && ClothLayerFit.IsSash(gear.Model, layer))
                _layers.FitSash(_positions, mesh.Positions, mesh.Indices, CollectionsMarshal.AsSpan(_torso), _shoulder);
        }
        if (drape)
            ChairClothDrape.Fit(body.Skeleton, _globals, _seatLift, mesh.Positions, _positions, _directions, mesh.Indices, mesh.VertexCount, _sit);
        if (_flowing && FlowingGarmentFit.IsSupportLayer(layer)) _flow.AddSupport(_positions);
        if (ClothLayerFit.IsRobeSupportLayer(layer)) _legs.Add(new(_positions, mesh.Indices, Rest: mesh.Positions));
        if (ClothLayerFit.IsSashSupportLayer(layer) || ClothLayerFit.IsOuterSupportLayer(layer))
        {
            bool full = layer == (int)Layer.Robe || _hasCloak && (layer == (int)Layer.Torso ||
                layer == (int)Layer.Tunic && !ClothLayerFit.IsSash(gear.Model, layer));
            _torso.Add(new(_positions, mesh.Indices, mesh.Culled, TorsoOnly: !full, Rest: mesh.Positions));
        }
    }
}
