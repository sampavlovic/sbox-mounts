# Hedgehog Engine (Sonic Generations)

Mounts the PC version of Sonic Generations. No game files are included; everything is read from the
player's own installation.

## Credits

- **[GenerationsRaytracing](https://github.com/blueskythlikesclouds/GenerationsRaytracing)** by
  Skyth: reference for the per-shader-family material math in `Assets/shaders/hedgehog.shader`.
  The repository had no license file when checked (2026-11-28), so this credit does not imply any
  permission to copy its code.
- **[BlueBlur](https://github.com/blueskythlikesclouds/BlueBlur)**, MIT License, Copyright (c) 2024
  Skyth: reference for how the game uploads its light scattering values (`Terrain.cs`).

## The game

The name tables Glitter's files index are read from the player's own `SonicGenerations.exe` when the
mount loads them, and are not part of this repository. The light scattering math in `Terrain.cs`
follows the game's own shaders.

Skeletal animation decoding (`Havok.cs`) was worked out from `SonicGenerations.exe` itself: the
Havok class layouts come from the reflection tables it ships, and spline decompression from its
`hkaSplineCompressedAnimation` sampler at `0x84B340` and the decoders it calls. The B-spline
evaluation is the standard textbook algorithm.

Character eyes follow the game's `ChrEye` breakdown (credited above): the head-anchored highlight
from `g_SonicEyeHighLightPosition`, and per-motion iris offsets from each clip's `_eyeL`/`_eyeR`
`.uv-anim` tracks. Skin falloff (`g_SonicSkinFalloffParam`) is the game's view-dependent rim.

The NPCs (`Code/Npcs`) take their tuning from the game's own data: Sonic's from
`#Sonic/Sonic.prm.xml`, the badniks' from the stages' set data (`EnemyMotora3D`,
`EnemyPawnPla3D`...). What the set data's speed types mean (`MoveSpeedType` 0/1/2 pick 0.5/0.75/1 m/s,
3 uses `MoveSpeed`) comes from the Moto Bug's parameter accessors in `SonicGenerations.exe`.

NPC sounds come out of the game's own .csb banks (CRI's @UTF tables, ADX audio decoded by `Audio/SoundBank.cs`),
following each cue's synth tree: layers play together, random groups pick one, underwater branches are skipped.
Stage music and ambience aren't played. Effects are the game's .gte files, hung off the models' `Effect_*` bones.

Sonic Generations and the Hedgehog Engine belong to SEGA. CPK and CRILAYLA are CRI Middleware
formats, Havok is a trademark of its owner, and LZX and cabinet files are Microsoft formats. This
project is not affiliated with or endorsed by any of them.
