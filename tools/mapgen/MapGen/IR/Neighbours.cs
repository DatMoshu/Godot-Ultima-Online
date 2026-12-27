using GUO.MapGen.Data;

namespace GUO.MapGen.IR;

/// <summary>The cells around a cell that lie on the map, clockwise from north, each with its direction bit; made for foreach.</summary>
public struct Neighbours(int cell, int width, int height)
{
    private readonly int _x = cell % width, _y = cell / width;
    private int _next;

    public (int Cell, byte Bit) Current { get; private set; }
    public readonly Neighbours GetEnumerator() => this;

    public bool MoveNext()
    {
        while (_next < EdgeShapes.Around.Length)
        {
            var (dx, dy, bit) = EdgeShapes.Around[_next++];
            int x = _x + dx, y = _y + dy;
            if ((uint)x >= (uint)width || (uint)y >= (uint)height) continue;
            Current = (y * width + x, bit);
            return true;
        }
        return false;
    }
}
