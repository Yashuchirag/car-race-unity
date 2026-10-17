# Track scenes kept out of Git

The six circuit scenes are left out of this repo on purpose (see `.gitignore`). They are
generated from the editor scripts and the track data, they are 48 to 116 MB each, and three
of them are over GitHub's 100 MB file limit. They exist only on this disk, in
`D:\Dev\CarRace\Assets\Scenes`, until they are rebuilt.

## The files

| Scene (`Assets/Scenes/`) | Size on 2026-09-27 | Built from |
|---|---|---|
| `Track Ardennes Circuit.unity` | 115.6 MB | `spa` |
| `Track Northants Aerodrome.unity` | 113.2 MB | `silverstone` |
| `Track Desert Park Circuit.unity` | 103.6 MB | `bahrain` |
| `Track Ise Bay Circuit.unity` | 99.5 MB | `suzuka` |
| `Track Royal Park Speedway.unity` | 86.5 MB | `monza` |
| `Track Airfield Test Circuit.unity` | 48.2 MB | `testcircuit` |

Each scene also has a folder of the same name holding its generated `Ground.asset` (about
15 MB), `LightingData.asset` and `ReflectionProbe-0.exr`, plus the `.meta` files for the
scene and the folder. All of these are ignored as well.

## Rebuilding them

Everything a scene is made from is in the repo: `Assets/Editor/TrackSceneBuilder.cs` with
`SceneryBuilder`, the track JSON in `Assets/Tracks` (copied from the code repo's
`Tracks_Data`), and the art under `Assets/Art`.

In the editor, use **CarRace > Build Track Scene > (circuit)** once for each of the six.

Headless, run once per circuit name from the table above, with the editor closed:

```
Unity.exe -batchmode -quit -projectPath D:\Dev\CarRace ^
  -executeMethod CarRace.UnityGame.EditorTools.TrackSceneBuilder.BuildFromCommandLine ^
  -track spa
```

Build Settings still list the six scenes by path, so a fresh clone shows them as missing
until they are rebuilt, and a player build needs all six in place first.

## The imaginary circuit and the proving ground

`Imaginary Circuit.unity` (44.9 MB on 2026-10-16) and `Proving Ground.unity` (15.7 MB), the
authored 3D layouts, are left out the same way, with their folders and `.meta` files. They are
built from `Assets/Tracks/journey.json` and `proving.json` (the code repo's `Tracks_Data`) by
**CarRace > Build Imaginary Circuit** and **CarRace > Build Proving Ground**, or headless, both at
once (or `-layout journey` or `-layout proving` for one):

```
Unity.exe -batchmode -quit -projectPath D:\Dev\CarRace ^
  -executeMethod CarRace.UnityGame.EditorTools.ImaginaryTrackBuilder.BuildFromCommandLine
```

**CarRace > Build Imaginary Circuit Player** and **Build Proving Ground Player** then build one
alone to `Builds\ImaginaryCircuit` or `Builds\ProvingGround`.

## Take care

- A rebuilt scene is not byte for byte the same file as the current one, though it builds
  the same circuit. That doesn't matter for the game.
- Checking out a commit from before 2026-09-27 (when the scenes were still tracked) and
  then coming back can make Git delete the scenes from disk. Copy `Assets/Scenes` somewhere
  first, or rebuild afterwards.
- A backup of the exact current scenes is a copy of `Assets/Scenes`, not a push.
