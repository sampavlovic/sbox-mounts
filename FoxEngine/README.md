# Fox Engine (Metal Gear Solid V: The Phantom Pain)

Mounts the PC version of Metal Gear Solid V: The Phantom Pain (`mgsvtpp`). No game files are included; everything is
read from the player's own installation, the QAR archives under `master/`.

## What it loads

- **Textures**: every `.ftex` (and its `.ftexs` mips). Cube maps become cube textures.
- **Models**: every `.fmdl` (LOD0, no skinning), with the `fox_model` shader for its base colour, normal and SRM maps.
  A model carries the character collision of the `.geom` beside it; a `.geom` with no model is loaded as invisible
  collision on its own.
- **Maps**: each location (`levels/afgh.scene`, `mafr`, `mtbs`, `cypr`...) from its level `.fox2` files: static models
  and model arrays, point and spot lights, the terrain from its `.htre` tiles, the collision the level places itself
  (`.geoms`), and reflection probes. Mother Base only builds the command platform.

## Reflections

Fox reflections are a single cube map at a time, never captured at runtime. `GrReflectionSetting` sets a location's
(`reflectionTexturePath`), and a `GeoTrap` whose condition runs a `TppReflectionSettingTrapCallbackDataElement` swaps in
another while the player stands in its `BoxShape`s (unit cubes under their transform). Each becomes an `EnvmapProbe`
using the game's own cube map: the location's covers its block's props (`block_common`: the whole level, pushed out so it
reads as being at infinity), a trap's covers its boxes at a higher priority. The probes' axes are Fox's, so they sample
the cubes with the game's directions. Fox cube maps are sRGB DXT with the six faces stored one after another per mip;
they're decoded to linear half floats. No probe is baked or captured in s&box.

## Collision

The game's collision is in `.geom` files: per group, a BVH of boxes over polygon leaves, and a 64-bit attribute mask.
Groups with bit 2 set (always together with bit 31) are the coarse collision characters move against, with their own
vertices; the rest (bits 1, 6-13, 18...) is what bullets, the camera and sight lines hit, and uses the model's vertex
buffer. Only character collision is loaded, as triangle mesh colliders: on models (`.geom` beside the `.fmdl`), on
collision placed without a model, and from the level's `.geoms` (`GeoxGeomSetLoader`), which are already in world space.
Props the game only gives bullet collision (posters, glass, cups) stay walk-through, as in the game; nothing falls back
to collision made from the render mesh.

## Credits

- **[mgsv-lookup-strings](https://github.com/TinManTex/mgsv-lookup-strings)** by TinManTex: the QAR file name dictionary
  (`Assets/data/foxengine/dictionaries/qar_dictionary.txt`, merged with the older bundled list), and the string lists
  used to look up hashed class and property names while working out the level data.
- **[CityHash](https://github.com/google/cityhash)**, MIT License, Copyright (c) 2011 Google, Inc.: the hash behind
  Fox's path and string codes (`Code/Formats/CityHash.cs`).
- The `.geom` collision layout, the cube map layout and the reflection setup were worked out from the game's own data
  files.

Metal Gear Solid V and the Fox Engine belong to Konami. This project is not affiliated with or endorsed by Konami.
