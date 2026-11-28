using System;

namespace HedgehogEngine;

/// <summary>
/// Plays a model's material animations from its archive: .uv-anim scrolls (a belt, a ring's glow) and .pt-anim texture
/// flips (a panel's arrows), looping on the clock so every copy of an object moves together, as in the game.
/// Materials are shared, so each is set once a frame for every renderer using it, and a model's tracks are found once.
/// </summary>
public sealed class MaterialAnimator : Component
{
	/// <summary>The archive the model and its animations are in.</summary>
	[Property] public string Archive { get; set; }

	record struct Track( Material Material, UvAnimation Scroll, UvAnimation Pattern, Texture[] Frames );

	// ponytail: static caches outlive a hotload's edits to this file; restart the editor if they look stale.
	static readonly Dictionary<(string, Model), Track[]> found = new();
	static readonly Dictionary<Material, float> setAt = new();

	Track[] tracks = [];

	protected override void OnStart()
	{
		var model = Components.Get<ModelRenderer>( FindMode.EverythingInSelfAndDescendants )?.Model;
		if ( Archive is null || model is null ) return;
		if ( !found.TryGetValue( (Archive, model), out tracks ) )
			found[(Archive, model)] = tracks = Find( Archive, model );
	}

	static Track[] Find( string archiveName, Model model )
	{
		var host = Audio.Mount;
		if ( host?.FindArchive( archiveName ) is not { } archive ) return [];

		// Each animation names its material inside; match those to the model's.
		var scrolls = new Dictionary<string, UvAnimation>( StringComparer.OrdinalIgnoreCase );
		var patterns = new Dictionary<string, UvAnimation>( StringComparer.OrdinalIgnoreCase );
		foreach ( var name in archive.Names )
		{
			bool pattern = name.EndsWith( ".pt-anim", StringComparison.OrdinalIgnoreCase );
			if ( !pattern && !name.EndsWith( ".uv-anim", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( archive.TryRead( name ) is not { } file ) continue;
			var animation = UvAnimation.Read( file, pattern );
			if ( animation.Material is { } material ) (pattern ? patterns : scrolls).TryAdd( material, animation );
		}

		var tracks = new List<Track>();
		foreach ( var material in model.Materials.Where( m => m is not null ).Distinct() )
		{
			var name = System.IO.Path.GetFileNameWithoutExtension( material.Name );
			var scroll = scrolls.GetValueOrDefault( name );
			var pattern = patterns.GetValueOrDefault( name );
			if ( scroll is null && pattern is null ) continue;
			var frames = pattern?.Textures.Select( t => host.LoadTexture( archive, t ) ).ToArray() ?? [];
			tracks.Add( new( material, scroll, pattern, frames ) );
		}
		return [.. tracks];
	}

	protected override void OnUpdate()
	{
		float now = Time.Now;
		foreach ( var (material, scroll, pattern, frames) in tracks )
		{
			if ( setAt.TryGetValue( material, out var at ) && at == now ) continue; // another copy already did
			setAt[material] = now;
			if ( scroll is not null )
			{
				var offset = scroll.Sample( now );
				material.Set( "g_vUvOffset", new Vector4( offset.x, offset.y, 0, 0 ) );
			}
			if ( pattern is not null && frames.Length > 0 )
			{
				int index = Math.Clamp( (int)pattern.Sample( now ).x, 0, frames.Length - 1 );
				if ( frames[index] is { } texture ) material.Set( "g_tDiffuse", texture );
			}
		}
	}
}
