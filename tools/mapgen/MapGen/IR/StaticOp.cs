namespace GUO.MapGen.IR;

/// <summary>One object on the map, at map cells.</summary>
public readonly record struct StaticOp(ushort X, ushort Y, sbyte Z, ushort Id, ushort Hue);
