using System;

namespace HedgehogEngine;

/// <summary>
/// One track pair of a .uv-anim: the U and V offsets a material's texture coordinates take over a motion.
/// Root: { data*, u32 dataSize, keyframes*, u32 keyframesSize, strings*, u32 stringsSize }; data is { material name,
/// texset name (string table offsets), u32 animationCount, animation*[] }; an animation is { name, f32 fps,
/// f32 start, f32 end, u32 setCount, set[] { u8 type (0 U, 1 V, ...), u8, u8, u8, u32 count, u32 first } }
/// and keyframes are { f32 frame, f32 value }. A .pt-anim is the same with a texture list after the strings
/// (Root + 24, its size at + 28: names back to back): its U track's values pick the texture, by index.
/// </summary>
sealed class UvAnimation
{
	public string Material { get; private init; }
	/// <summary>A .pt-anim's textures, which <see cref="Sample"/>'s x indexes.</summary>
	public string[] Textures { get; private init; } = [];
	float fps, start, end;
	(float Frame, float Value)[] u = [], v = [];

	public static UvAnimation Read( byte[] file, bool pattern = false )
	{
		var m = new Mirage( file );
		int data = m.Ptr( m.Root ), keys = m.Ptr( m.Root + 8 ), strings = m.Ptr( m.Root + 16 );
		var result = new UvAnimation
		{
			Material = m.Str( strings + m.I32( data ) ),
			Textures = pattern ? System.Text.Encoding.ASCII.GetString( m.Data, m.Ptr( m.Root + 24 ), m.I32( m.Root + 28 ) ).Split( (char)0, StringSplitOptions.RemoveEmptyEntries ) : [],
		};
		if ( m.I32( data + 8 ) == 0 ) return result;

		int animation = m.Ptr( data + 12 ); // Sonic's carry one, "default"
		result.fps = m.F32( animation + 4 );
		result.start = m.F32( animation + 8 );
		result.end = m.F32( animation + 12 );
		for ( int s = 0; s < m.I32( animation + 16 ); s++ )
		{
			int set = animation + 20 + s * 12;
			var track = new (float, float)[m.I32( set + 4 )];
			for ( int k = 0; k < track.Length; k++ )
			{
				int key = keys + (m.I32( set + 8 ) + k) * 8;
				track[k] = (m.F32( key ), m.F32( key + 4 ));
			}
			if ( m.Data[set] == 0 ) result.u = track;
			else if ( m.Data[set] == 1 ) result.v = track;
		}
		return result;
	}

	/// <summary>The offset <paramref name="seconds"/> into the motion, wrapping like the looping clip does.</summary>
	public Vector2 Sample( float seconds )
	{
		float length = end - start;
		float frame = start + (length > 0 ? (seconds * fps) % length : 0);
		return new Vector2( Sample( u, frame ), Sample( v, frame ) );
	}

	static float Sample( (float Frame, float Value)[] track, float frame )
	{
		if ( track.Length == 0 ) return 0;
		int i = Array.FindIndex( track, k => k.Frame > frame );
		if ( i <= 0 ) return i == 0 ? track[0].Value : track[^1].Value;
		var (f0, v0) = track[i - 1];
		var (f1, v1) = track[i];
		return MathX.Lerp( v0, v1, (frame - f0) / MathF.Max( f1 - f0, 1e-5f ) );
	}
}

/// <summary>Each skinned model's eye tracks per clip: {clip}_eyeL/_eyeR.uv-anim beside it in its archive.</summary>
static class EyeAnimations
{
	static readonly Dictionary<string, Dictionary<string, (UvAnimation Left, UvAnimation Right)>> models = new( StringComparer.OrdinalIgnoreCase );

	public static void Add( string model, Archive archive, IEnumerable<string> clips )
	{
		var eyes = new Dictionary<string, (UvAnimation, UvAnimation)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var clip in clips )
		{
			var left = archive.TryRead( clip + "_eyeL.uv-anim" ) is { } l ? UvAnimation.Read( l ) : null;
			var right = archive.TryRead( clip + "_eyeR.uv-anim" ) is { } r ? UvAnimation.Read( r ) : null;
			if ( left is not null || right is not null ) eyes[clip] = (left, right);
		}
		if ( eyes.Count > 0 ) lock ( models ) models[model] = eyes;
	}

	public static void Clear()
	{
		lock ( models ) models.Clear();
	}

	public static (UvAnimation Left, UvAnimation Right) Find( Model model, string clip )
	{
		if ( model is null || clip is null ) return default;
		lock ( models )
			return (models.GetValueOrDefault( model.ResourcePath ?? "" ) ?? models.GetValueOrDefault( model.Name ?? "" ))?.GetValueOrDefault( clip ) ?? default;
	}
}

/// <summary>
/// A clip's .tbbin timeline: sound tracks and the frames (60 per second) their cues fire on. Big-endian
/// { u16 0xFEFF, "TB", u32 version, u32, u32 trackCount, u32 eventCount, track[] (40 bytes: { u32 type, u32 bank
/// offset, length, u32 cue offset, length, ... }; type 2 plays a sound), event[] (68 bytes: { u32 track, u32,
/// u32 start, u32 end, u32 kind, u32, u32 bone offset, length, ... }), strings }.
/// </summary>
static class ClipEvents
{
	public readonly record struct Sound( float Time, string Bank, string Cue, string Bone );

	static readonly Dictionary<string, Dictionary<string, Sound[]>> models = new( StringComparer.OrdinalIgnoreCase );

	public static Sound[] Read( byte[] data, Func<string, string> bankPath )
	{
		if ( data.Length < 0x14 || data[2] != (byte)'T' || data[3] != (byte)'B' ) return [];
		int I( int at ) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian( data.AsSpan( at ) );
		int tracks = I( 0x0C ), events = I( 0x10 ), strings = 0x14 + tracks * 40 + events * 68;
		string S( int offset, int length ) => length <= 0 || strings + offset + length > data.Length ? null : System.Text.Encoding.ASCII.GetString( data, strings + offset, length );
		var sounds = new List<Sound>();
		for ( int e = 0; e < events; e++ )
		{
			int at = 0x14 + tracks * 40 + e * 68, track = I( at );
			if ( (uint)track >= (uint)tracks ) continue;
			int t = 0x14 + track * 40;
			if ( I( t ) != 2 ) continue;
			var bank = S( I( t + 4 ), I( t + 8 ) );
			var cue = S( I( t + 12 ), I( t + 16 ) );
			if ( bank is null || cue is null || bankPath( bank ) is not { } path ) continue;
			sounds.Add( new Sound( I( at + 8 ) / 60f, path, cue, S( I( at + 24 ), I( at + 28 ) ) ) );
		}
		return [.. sounds.OrderBy( s => s.Time )];
	}

	public static void Add( string model, string clip, Sound[] sounds )
	{
		if ( sounds.Length == 0 ) return;
		lock ( models )
		{
			if ( !models.TryGetValue( model, out var clips ) ) models[model] = clips = new( StringComparer.OrdinalIgnoreCase );
			clips[clip] = sounds;
		}
	}

	public static Sound[] Get( Model model, string clip )
	{
		if ( model is null || clip is null ) return [];
		lock ( models )
			return (models.GetValueOrDefault( model.ResourcePath ?? "" ) ?? models.GetValueOrDefault( model.Name ?? "" ))?.GetValueOrDefault( clip ) ?? [];
	}

	public static void Clear()
	{
		lock ( models ) models.Clear();
	}
}
