using System;
using System.IO;

namespace HedgehogEngine;

/// <summary>
/// A skinned model's skeletal animations: its X.skl.hkx names the skeleton, and every .anm.hkx in the same archive
/// bound to that skeleton becomes one of the model's animations, named after its file. Each clip's eye tracks
/// ({clip}_eyeL/_eyeR.uv-anim) are kept for <see cref="HedgehogCharacter"/>.
/// </summary>
static class SkeletalAnimation
{
	static readonly Sandbox.Diagnostics.Logger Log = new( "HedgehogEngine" );

	// Models whose motions ship in other archives: the Egg Pawn body is common, and each stage brings its pawn types'
	// sets (Planet Wisp's pickaxe pawn; Seaside Hill's punch, lance, gun and shield pawns). Clip prefixes don't clash.
	// ponytail: by hand; the game loads the set for the placed enemy's type.
	// A switch, not a static dictionary: hotload keeps static values, so a table would miss edits until a restart.
	static string[] MotionArchives( string model ) => model.ToLowerInvariant() switch
	{
		"enm_eggpawn_hd" => ["EnemyEPawnPLA", "EnemyEPawnSSH"],
		"chr_shadow_hd" => ["shadow"], // his rival-fight set (bsd) has no idle or fidgets; the hub's does
		// The result screens' held poses (no long lead-in) greet whoever the Sonics are curious about.
		"chr_sonic_hd" => ["SonicRankS", "SonicRankA", "SonicRankB"],
		"chr_classic_sonic_hd" => ["SonicClassicRankS", "SonicClassicRankA", "SonicClassicRankB"],
		_ => null,
	};

	// Clips the game plays as a layer over the rest (the Spinner's "Wing" layer turns its body whatever else it does).
	static readonly HashSet<string> LayerClips = new( StringComparer.OrdinalIgnoreCase ) { "spn_roll_wing_loop" };

	public static void Add( GenerationsMount host, Archive archive, string model, ModelBuilder builder, List<ModelLoader.Bone> bones, string resource )
	{
		var stem = Path.GetFileNameWithoutExtension( model );
		if ( host.Read( archive, stem + ".skl.hkx" ) is not { } skl ) return;
		var (skeleton, skeletonBones) = HavokAnimation.ReadSkeleton( new Packfile( skl ) );
		if ( skeleton is null ) return;

		// Skeleton bone -> model bone, and every model bone's bind pose relative to its parent for untracked bones.
		var index = bones.Select( ( b, i ) => (b.Name, i) ).ToDictionary( b => b.Name, b => b.i, StringComparer.OrdinalIgnoreCase );
		var toModel = skeletonBones.Select( n => index.GetValueOrDefault( n, -1 ) ).ToArray();
		var bind = bones.Select( b =>
		{
			var world = new Transform( b.Position, b.Rotation );
			return b.Parent is { } p && index.TryGetValue( p, out var pi ) ? new Transform( bones[pi].Position, bones[pi].Rotation ).ToLocal( world ) : world;
		} ).ToArray();

		var parents = bones.Select( b => b.Parent is { } p && index.TryGetValue( p, out var pi ) ? pi : -1 ).ToArray();
		var feet = new[] { "Foot_L", "Foot_R" }.Select( n => index.GetValueOrDefault( n, -1 ) ).Where( i => i >= 0 ).ToArray();

		// Bones with no parent, or whose parent has none: where Hedgehog characters carry root motion (Root, Reference).
		var rootBones = bones.Select( ( b, i ) => (b, i) ).Where( x => x.b.Parent is null || bones.FirstOrDefault( p => p.Name == x.b.Parent ).Parent is null ).Select( x => x.i ).ToArray();
		var sources = MotionArchives( stem ) is { } others ? others.Select( host.FindArchive ).Prepend( archive ).Where( a => a is not null ).Distinct().ToArray() : [archive];
		var clips = new List<string>();
		foreach ( var (source, name) in sources.SelectMany( a => a.Names.Where( n => n.EndsWith( ".anm.hkx", StringComparison.OrdinalIgnoreCase ) ).Order( StringComparer.OrdinalIgnoreCase ).Select( n => (a, n) ) ) )
		{
			(int[] TrackBones, float FrameRate, List<HavokAnimation.Pose[]> Frames)? animation;
			try
			{
				animation = HavokAnimation.Read( new Packfile( source.Read( name ) ), skeleton );
			}
			catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException )
			{
				Log.Warning( $"{name}: {e.Message}" ); // a couple of files are Havok tagfiles rather than packfiles
				continue;
			}
			if ( animation is not { } a || a.Frames.Count == 0 ) continue;

			var clip = name[..^".anm.hkx".Length];
			clips.Add( clip );
			// ponytail: loops by name (sn_idle_loop, ..._loop_eyeL); the game's per-character animation tables would be exact.
			var anim = builder.AddAnimation( clip, a.FrameRate ).WithLooping( clip.Contains( "loop", StringComparison.OrdinalIgnoreCase ) );
			var frames = a.Frames.Select( poses =>
			{
				var pose = bind.ToArray();
				for ( int t = 0; t < poses.Length; t++ )
				{
					int bone = (uint)a.TrackBones[t] < (uint)toModel.Length ? toModel[a.TrackBones[t]] : -1;
					if ( bone >= 0 ) pose[bone] = Convert( poses[t] );
				}
				return pose;
			} ).ToList();

			// Root motion: a clip that walks its root bones forward is played in place, and its pace kept so the
			// character can move at the speed its feet do.
			float travelled = 0;
			foreach ( int root in rootBones )
			{
				var drift = (frames[^1][root].Position - frames[0][root].Position).WithZ( 0 );
				if ( drift.Length < 1 ) continue;
				travelled += drift.Length;
				for ( int f = 0; f < frames.Count; f++ )
					frames[f][root].Position -= drift * (f / (float)Math.Max( frames.Count - 1, 1 ));
			}
			float duration = Math.Max( frames.Count - 1, 1 ) / a.FrameRate;
			if ( travelled > 0 && frames.Count > 1 )
				ClipSpeeds.Set( resource, clip, travelled / ModelLoader.Scale / duration );
			else if ( feet.Length == 2 && clip.Contains( "loop", StringComparison.OrdinalIgnoreCase ) && Stride( frames, parents, feet ) is > 1 and var stride )
				ClipSpeeds.Set( resource, clip, stride * 2 / ModelLoader.Scale / duration ); // each foot sweeps back once per cycle, over about half of it
			foreach ( var pose in frames )
				anim.AddFrame( pose );
			if ( LayerClips.Contains( clip ) )
				ClipLayers.Set( resource, clip, bones.Select( b => b.Name ).ToArray(), [.. frames], a.FrameRate );

			// Its timeline's sound cues; banks are found wherever the game keeps them (52ENM_EPN -> EnemyEPawnCommon).
			if ( source.TryRead( clip + ".tbbin" ) is { } timeline )
				ClipEvents.Add( resource, clip, ClipEvents.Read( timeline, bank => host.Locate( source, bank + ".csb" ) is { } where ? $"{where.Path}/{bank}.csb" : null ) );
		}
		EyeAnimations.Add( resource, sources.FirstOrDefault() ?? archive, clips );
	}

	/// <summary>
	/// How far the feet sweep along the model's forward axis over an in-place cycle, averaged over both, in inches:
	/// the ground a step covers, so the clip's pace when its feet are to stay planted.
	/// </summary>
	static float Stride( List<Transform[]> frames, int[] parents, int[] feet )
	{
		var range = new (float Min, float Max)[feet.Length];
		Array.Fill( range, (float.MaxValue, float.MinValue) );
		var world = new Transform[parents.Length];
		foreach ( var pose in frames )
		{
			for ( int b = 0; b < parents.Length; b++ )
				world[b] = parents[b] < 0 ? pose[b] : world[parents[b]].ToWorld( pose[b] );
			for ( int f = 0; f < feet.Length; f++ )
			{
				float x = world[feet[f]].Position.x;
				range[f] = (MathF.Min( range[f].Min, x ), MathF.Max( range[f].Max, x ));
			}
		}
		return range.Average( r => r.Max - r.Min );
	}

	/// <summary>
	/// A Havok local pose in s&amp;box space. Bones take the same axis swap as everything else (see
	/// <see cref="ModelLoader.Convert"/>), so local rotations are conjugated by it: their axes swap the same way.
	/// </summary>
	static Transform Convert( HavokAnimation.Pose p ) => new(
		ModelLoader.Convert( p.Translation ) * ModelLoader.Scale,
		new Rotation( p.Rotation.Z, p.Rotation.X, p.Rotation.Y, p.Rotation.W ),
		ModelLoader.Convert( p.Scale ) );
}

/// <summary>How fast each root-motion clip travels, in metres per second, per model.</summary>
static class ClipSpeeds
{
	static readonly Dictionary<string, Dictionary<string, float>> models = new( StringComparer.OrdinalIgnoreCase );

	public static void Set( string model, string clip, float speed )
	{
		lock ( models )
		{
			if ( !models.TryGetValue( model, out var clips ) ) models[model] = clips = new( StringComparer.OrdinalIgnoreCase );
			clips[clip] = speed;
		}
	}

	/// <summary>The clip's pace, or null when it plays in place.</summary>
	public static float? Get( Model model, string clip )
	{
		if ( model is null || clip is null ) return null;
		lock ( models )
			return (models.GetValueOrDefault( model.ResourcePath ?? "" ) ?? models.GetValueOrDefault( model.Name ?? "" ))?.TryGetValue( clip, out var s ) == true ? s : null;
	}

	public static void Clear()
	{
		lock ( models ) models.Clear();
	}
}

/// <summary>Layer clips' decoded local poses, for code that blends them over the playing sequence itself.</summary>
static class ClipLayers
{
	public sealed record Layer( string[] Bones, Transform[][] Frames, float FrameRate )
	{
		/// <summary>Bone <paramref name="bone"/>'s local pose <paramref name="seconds"/> in, looping.</summary>
		public Transform? Sample( int bone, float seconds )
		{
			if ( Frames.Length == 0 || (uint)bone >= (uint)Bones.Length ) return null;
			float f = (seconds * FrameRate) % Frames.Length;
			if ( f < 0 ) f += Frames.Length;
			int a = (int)f, b = (a + 1) % Frames.Length;
			var x = Frames[a][bone];
			var y = Frames[b][bone];
			return new Transform( Vector3.Lerp( x.Position, y.Position, f - a ), Rotation.Slerp( x.Rotation, y.Rotation, f - a ), x.Scale );
		}
	}

	static readonly Dictionary<string, Dictionary<string, Layer>> models = new( StringComparer.OrdinalIgnoreCase );

	public static void Set( string model, string clip, string[] bones, Transform[][] frames, float frameRate )
	{
		lock ( models )
		{
			if ( !models.TryGetValue( model, out var clips ) ) models[model] = clips = new( StringComparer.OrdinalIgnoreCase );
			clips[clip] = new Layer( bones, frames, frameRate );
		}
	}

	public static Layer Get( Model model, string clip )
	{
		if ( model is null ) return null;
		lock ( models )
			return (models.GetValueOrDefault( model.ResourcePath ?? "" ) ?? models.GetValueOrDefault( model.Name ?? "" ))?.GetValueOrDefault( clip );
	}

	public static void Clear()
	{
		lock ( models ) models.Clear();
	}
}
