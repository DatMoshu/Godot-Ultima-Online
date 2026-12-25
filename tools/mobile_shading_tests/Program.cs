// SPDX-License-Identifier: BSD-2-Clause
using System.Numerics;
using System.Text.Json.Nodes;
using GUO.Renderer.Uohd.Skeletal;

void Check(bool value, string name)
{
    if (!value) throw new Exception(name);
}

void Reject<T>(Action operation) where T : Exception
{
    try { operation(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

var baseTexture = new CpuBaseColorTexture();
baseTexture.ReadRegions(new JsonArray("belly", "membrane"));
var red = baseTexture.WithColorGain(new Vector3(2, 1, 1),
    new Dictionary<string, Vector3> { ["membrane"] = new(0, 1, 1) });
byte[] original = [128, 90, 70, 255, 128, 90, 70, 254, 128, 90, 70, 253];
byte[] pixels = [..original];
red.ApplyPalette(pixels);
Check(pixels.SequenceEqual(new byte[] { 176, 90, 70, 255, 176, 90, 70, 254, 0, 90, 70, 253 }),
    "Linear gain, inherited belly gain, membrane override and preserved indices");
pixels = [..original];
baseTexture.ApplyPalette(pixels);
Check(pixels.SequenceEqual(original), "Alias must not recolor the source");
Reject<InvalidDataException>(() => red.ApplyPalette([1, 2, 3, 252]));
Reject<ArgumentException>(() => baseTexture.WithColorGain(Vector3.One,
    new Dictionary<string, Vector3> { ["unknown"] = Vector3.One }));
Reject<ArgumentException>(() => new CpuBaseColorTexture().ReadRegions(new JsonArray("eye", "eye")));

var shadow = new MobileSelfShadow();
Vector3[] mesh = [new(-1,-1,1), new(1,-1,1), new(0,1,1), new(0,0,0), new(0,0,1)];
shadow.Build(mesh, mesh.Length, [0,1,2], Vector3.UnitZ);
Check(shadow.Coverage(3, 1) > .99f, "Receiver under wing");
Check(shadow.Coverage(4, 1) == 0, "Lit face must not shadow itself");
shadow.Build(mesh, mesh.Length, [0,1,2], -Vector3.UnitZ);
Check(shadow.Coverage(3, 1) == 0, "Changing pose must clear previous shadow");
Console.WriteLine("Mobile shading checks passed.");
