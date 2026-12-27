using GUO.MapGen.IR;

namespace GUO.MapGen.Placement;

/// <summary>
/// Which cells hold a plant or rock, and the ground height it was placed on. Placers skip taken cells; Static
/// Resnap uses the heights to move objects when a later check changed the land under them.
/// </summary>
public sealed class OccupancyGrid(GenIR ir)
{
    private readonly bool[] _taken = new bool[ir.TileCount];
    private readonly sbyte[] _groundZ = new sbyte[ir.TileCount];
    private readonly List<StaticOp[]> _groups = new();

    /// <summary>Groups of two or more objects; one that loses a piece is removed whole.</summary>
    public IReadOnlyList<StaticOp[]> Groups => _groups;

    public bool IsFree(int x, int y) => !_taken[ir.Index(x, y)];

    /// <summary>Adds the objects to the map when every cell under them is free.</summary>
    public bool TryPlace(params StaticOp[] ops)
    {
        foreach (var op in ops) if (!IsFree(op.X, op.Y)) return false;
        foreach (var op in ops)
        {
            int i = ir.Index(op.X, op.Y);
            _taken[i] = true;
            _groundZ[i] = ir.Height_Z![i];
            ir.StaticOps.Add(op);
        }
        if (ops.Length > 1) _groups.Add(ops);
        return true;
    }

    public bool TryGround(int index, out sbyte z)
    {
        z = _groundZ[index];
        return _taken[index];
    }
}
