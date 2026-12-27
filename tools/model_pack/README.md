# model_pack

Builds and checks the 3D model pack that players can install for the 3D views
(`docs/data_formats.md`, "Downloaded models"). A pack holds shapes and, for every face, the place in UO's own art that
paints it. **It holds no picture, no colour and no hash of a UO file.** The client paints it from the player's own files.

```
python tools/model_pack/run.py build --sources FILE --out PACK.zip --choices choices.json
python tools/model_pack/run.py build ... --only 0x3E59,0x3E5B     make these again, keep the rest
python tools/model_pack/run.py choices --review DB --out choices.json --set SOURCE=SET
python tools/model_pack/run.py check PACK.zip
python tools/model_pack/test_model_pack.py                        tests; no client data needed
```

Launcher: `launchers/pipeline/07_model_pack.bat` / `.sh`. Needs Python 3.12 with NumPy, and `UO_CLIENT_DATA` for `build`,
which reads from it the size of each piece of art and which of its pixels are painted. Colours are never read.

| File | Does |
|---|---|
| `shapes.py` | the shape file, written and read. The client's copy is `Game/WorldModels/ModelPack.cs`; change them together |
| `paint.py` | finds the paint of every face |
| `tidy.py` | drops faces that never show and joins faces in one plane; the client copies every corner while walking |
| `finishes.json` | hand-written paint for models that do not stand where UO's picture shows the object, such as sails |
| `run.py` | reads the sources, writes the pack, refuses what does not belong in one |

## How a face gets its paint

1. A finish from `finishes.json`, if its part has one. The cut edge of a roof piece takes the straw or shingles
   beside it, so that a ridge shows no line.
2. A face UO's camera sees takes the pixels UO paints there.
3. A face it does not see follows its author's rule: the face across from it, another drawing, or a swatch.
4. Otherwise it takes the other side of something thin, then a plain side of the object if it is a whole back, then the
   near side mirrored.
5. Where a model reaches past its drawing, a solid face would land on empty pixels and show streaks. It takes a clean
   sample of the object's own art instead.

To fix a badly painted object, add a finish or change a rule here. The client needs no new version for it.

## Sources

`--sources` is a JSON file with the pack's `name` and its `sets`, best first. Paths are relative to that file. Keep it out of
the repository, because it names folders on your machine.

```json
{"name": "My models", "sets": [
  {"id": "foo", "kind": "recipes", "title": "UltimateAssets", "credit": "...", "licence": "BSD 2-Clause",
   "licenceFile": "LICENSE", "source": "UltimateAssets", "commit": "...", "list": "index.json", "folder": "meshes"}]}
```

`list` is `{"0x0006": {"cat": "world", "mesh": "file"}}`. `recipes` are UltimateAssets `mesh.json` files. `models` are `.glb`
files, of which only positions and indices are read.

`choices` reads a review database: the table `compare` (`graphic`, `ours`, `verdict`, `lead_verdict`) and the table `model`
(`id`, `source`). Only a person's word counts. The lead's comes before the reviewer's, and a program's guess is not used.
