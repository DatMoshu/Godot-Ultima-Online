using GUO.MapGen.IR;
using GUO.MapGen.Output;

namespace GUO.MapGen.Tests;

public class MapFilesTests
{
    private static MapFiles Sample(params StaticOp[] objects)
    {
        const int w = 64, h = 72;
        return new MapFiles
        {
            Width = w, Height = h, Statics = objects.ToList(),
            Land = Enumerable.Range(0, w * h).Select(i => (ushort)(i % 0x4000)).ToArray(),
            Z = Enumerable.Range(0, w * h).Select(i => (sbyte)(i % 200 - 100)).ToArray(),
        };
    }

    private static string Temp() => TestWorld.TempFolder("guo-map-");

    [Fact]
    public void ReadsBackWhatItWrote()
    {
        var map = Sample(new(63, 71, 5, 0x0CCA, 3), new(0, 0, -4, 0x1797, 0), new(9, 8, 127, 0xFFFF, 0xFFFF), new(0, 0, 9, 0x0CCB, 0));
        string dir = Temp();
        map.Write(dir, 4);
        Assert.True(map.Same(MapFiles.Read(dir, 4, 64, 72)));
        Assert.True(File.Exists(Path.Combine(dir, "statics4.mul")));
    }

    [Fact]
    public void ObjectsInTheFirstBlockDoNotStartAtOffsetZero()
    {
        // The client takes a block that starts at offset 0 for an empty one.
        string dir = Temp();
        Sample(new StaticOp(1, 1, 0, 0x0CCA, 0)).Write(dir, 0);
        var index = File.ReadAllBytes(Path.Combine(dir, "staidx0.mul"));
        Assert.Equal(7, BitConverter.ToInt32(index, 0));
        Assert.Equal(7, BitConverter.ToInt32(index, 4));
        Assert.Equal(-1, BitConverter.ToInt32(index, 12));
        Assert.Equal(new byte[7], File.ReadAllBytes(Path.Combine(dir, "statics0.mul"))[..7]);
    }

    [Fact]
    public void AMapWithoutObjectsHasAnEmptyFile()
    {
        string dir = Temp();
        Sample().Write(dir, 0);
        Assert.Empty(File.ReadAllBytes(Path.Combine(dir, "statics0.mul")));
        Assert.Empty(MapFiles.Read(dir, 0, 64, 72).Statics);
    }

    [Fact]
    public void AWrongSizeIsRefused()
    {
        string dir = Temp();
        Sample().Write(dir, 0);
        Assert.Throws<InvalidDataException>(() => MapFiles.Read(dir, 0, 72, 72));
    }

    [Fact]
    public void AChangedMapIsNotTheSame()
    {
        var a = Sample(new StaticOp(1, 1, 0, 5, 0));
        Assert.False(a.Same(Sample(new StaticOp(1, 1, 1, 5, 0))));
        Assert.False(a.Same(Sample()));
    }
}
