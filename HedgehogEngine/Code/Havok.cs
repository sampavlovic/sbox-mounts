using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Affine = System.Numerics.Matrix4x4;

namespace HedgehogEngine;

/// <summary>
/// Havok binary packfile: section headers, then the data section's pointer fixups (local and global) and its
/// virtual fixups, which give every object's offset and class name.
/// </summary>
sealed class Packfile
{
	readonly byte[] data;
	readonly int start;
	readonly Dictionary<int, int> pointers = new();
	readonly Dictionary<int, string> types = new();
	public readonly List<(int Offset, string Type)> Objects = new();

	public Packfile( byte[] file )
	{
		data = file;
		if ( BinaryPrimitives.ReadUInt32LittleEndian( file ) != 0x57E0E057 || file[16] != 4 || file[17] != 1 )
			throw new InvalidDataException( "Not a 32-bit little-endian Havok packfile." );

		int Section( string name ) // { char name[20], i32 start, local, global, virtual, exports, imports, end }
		{
			for ( int i = 0; i < BinaryPrimitives.ReadInt32LittleEndian( file.AsSpan( 20 ) ); i++ )
				if ( Encoding.ASCII.GetString( file, 64 + i * 48, name.Length ) == name ) return 64 + i * 48;
			throw new InvalidDataException( $"Havok packfile has no {name} section." );
		}
		int Field( int section, int index ) => BinaryPrimitives.ReadInt32LittleEndian( file.AsSpan( section + 20 + index * 4 ) );

		int classnames = Field( Section( "__classnames__" ), 0 );
		int section = Section( "__data__" );
		start = Field( section, 0 );
		int local = start + Field( section, 1 ), global = start + Field( section, 2 ), virt = start + Field( section, 3 ), end = start + Field( section, 4 );

		for ( int p = local; p + 8 <= global; p += 8 )
			if ( I32( p - start ) != -1 ) pointers[I32( p - start )] = I32( p - start + 4 );
		for ( int p = global; p + 12 <= virt; p += 12 )
			if ( I32( p - start ) != -1 ) pointers[I32( p - start )] = I32( p - start + 8 );
		for ( int p = virt; p + 12 <= end; p += 12 )
		{
			int offset = I32( p - start );
			if ( offset == -1 ) continue;
			int name = classnames + I32( p - start + 8 );
			types[offset] = Encoding.ASCII.GetString( file, name, Array.IndexOf( file, (byte)0, name ) - name );
			Objects.Add( (offset, types[offset]) );
		}
	}

	public string Type( int offset ) => types.GetValueOrDefault( offset, "null" );
	public int Pointer( int at ) => pointers.TryGetValue( at, out var target ) ? target : -1;
	public int I32( int at ) => BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( start + at ) );
	public float F32( int at ) => BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( start + at ) );
	public byte U8( int at ) => data[start + at];
	public ushort U16( int at ) => BinaryPrimitives.ReadUInt16LittleEndian( data.AsSpan( start + at ) );
	public short I16( int at ) => BinaryPrimitives.ReadInt16LittleEndian( data.AsSpan( start + at ) );
	public string Str( int at ) => Encoding.ASCII.GetString( data, start + at, Array.IndexOf( data, (byte)0, start + at ) - start - at );
	public System.Numerics.Vector3 Vector( int at ) => new( F32( at ), F32( at + 4 ), F32( at + 8 ) );
	public System.Numerics.Quaternion Quaternion( int at ) => new( F32( at ), F32( at + 4 ), F32( at + 8 ), F32( at + 12 ) );

	// hkTransform: three rotation columns then the translation, as a row-vector matrix.
	public Affine Transform( int at )
	{
		var x = Vector( at ); var y = Vector( at + 16 ); var z = Vector( at + 32 ); var t = Vector( at + 48 );
		return new Affine( x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1 );
	}
}

/// <summary>
/// Skeletons and the animations bound to them, decoded to one local pose per frame (Havok space, metres). Class
/// layouts come from SonicGenerations.exe's Havok 2010 reflection tables; spline decoding follows the sampler of
/// hkaSplineCompressedAnimation there (0x84B340) and the decoders it calls.
/// </summary>
static class HavokAnimation
{
	public record struct Pose( System.Numerics.Vector3 Translation, System.Numerics.Quaternion Rotation, System.Numerics.Vector3 Scale );

	/// <summary>hkaSkeleton { ..., name* +8, ..., hkArray&lt;hkaBone { name*, bool lockTranslation }&gt; bones +24, ... }.</summary>
	public static (string Name, string[] Bones) ReadSkeleton( Packfile h )
	{
		foreach ( var (skeleton, type) in h.Objects )
		{
			if ( type != "hkaSkeleton" ) continue;
			int bones = h.Pointer( skeleton + 24 );
			return (h.Str( h.Pointer( skeleton + 8 ) ), Enumerable.Range( 0, h.I32( skeleton + 28 ) ).Select( i => h.Str( h.Pointer( bones + i * 8 ) ) ).ToArray());
		}
		return (null, []);
	}

	/// <summary>
	/// The animation an hkaAnimationBinding { ..., originalSkeletonName* +8, animation* +12, hkArray&lt;i16&gt;
	/// transformTrackToBoneIndices +16 } binds to <paramref name="skeleton"/>: each track's skeleton bone (track i drives
	/// bone i without a table), the frame rate and every frame's track poses. Null when nothing binds to it.
	/// </summary>
	public static (int[] TrackBones, float FrameRate, List<Pose[]> Frames)? Read( Packfile h, string skeleton )
	{
		// Some clips (the Spinner's idle and wing loops) were exported bound to a placeholder skeleton named "Root";
		// their tracks still follow the archive's skeleton, so they're taken when nothing binds to it by name.
		var bindings = h.Objects.Where( o => o.Type == "hkaAnimationBinding" ).Select( o => (o.Offset, Name: h.Str( h.Pointer( o.Offset + 8 ) )) ).ToList();
		var chosen = bindings.Where( b => b.Name == skeleton ).Concat( bindings.Where( b => b.Name == "Root" ) ).Take( 1 );
		foreach ( var (binding, _) in chosen )
		{

			// hkaAnimation { ..., i32 type +8, f32 duration +12, i32 numberOfTransformTracks +16, ... }
			int animation = h.Pointer( binding + 12 ), tracks = h.I32( animation + 16 );
			int table = h.Pointer( binding + 16 ), mapped = h.I32( binding + 20 );
			var bones = Enumerable.Range( 0, tracks ).Select( i => i < mapped ? h.I16( table + i * 2 ) : i ).ToArray();

			switch ( h.Type( animation ) )
			{
				case "hkaSplineCompressedAnimation":
					return (bones, 1 / h.F32( animation + 64 ), Spline( h, animation, tracks ));
				case "hkaInterleavedUncompressedAnimation":
				{
					// hkArray<hkQsTransform> transforms +40: every track of frame 0, then of frame 1...
					int transforms = h.Pointer( animation + 40 ), count = h.I32( animation + 44 );
					var frames = new List<Pose[]>();
					for ( int f = 0; f + tracks <= count; f += tracks )
						frames.Add( Enumerable.Range( f, tracks ).Select( i => QsTransform( h, transforms + i * 48 ) ).ToArray() );
					float duration = h.F32( animation + 12 );
					return (bones, frames.Count > 1 && duration > 0 ? (frames.Count - 1) / duration : 60, frames);
				}
				default:
					throw new NotSupportedException( $"Havok animation type {h.Type( animation )} isn't supported." );
			}
		}
		return null;
	}

	// hkQsTransform: translation, rotation, scale, each 16 bytes.
	static Pose QsTransform( Packfile h, int at ) => new( h.Vector( at ), h.Quaternion( at + 16 ), h.Vector( at + 32 ) );

	/// <summary>
	/// hkaSplineCompressedAnimation { ..., i32 numFrames +40, numBlocks +44, maxFramesPerBlock +48, maskAndQuantizationSize +52,
	/// f32 blockDuration +56, blockInverseDuration +60, frameDuration +64, hkArray&lt;u32&gt; blockOffsets +68, ...,
	/// hkArray&lt;u8&gt; data +116 }. A block starts with four bytes per track (quantization, then position, rotation and
	/// scale masks), then holds every track's position, rotation and scale, each padded to four bytes.
	/// </summary>
	static List<Pose[]> Spline( Packfile h, int a, int tracks )
	{
		int frames = h.I32( a + 40 ), blocks = h.I32( a + 44 ), perBlock = Math.Max( h.I32( a + 48 ) - 1, 1 ), maskSize = h.I32( a + 52 );
		int blockOffsets = h.Pointer( a + 68 ), data = h.Pointer( a + 116 );
		var result = new List<Pose[]>( frames );
		for ( int f = 0; f < frames; f++ )
		{
			// The game samples a frame plus a fraction, the frame clamped to the second last: the final frame is the
			// end of the last segment.
			int frame = Math.Min( f, Math.Max( frames - 2, 0 ) );
			int block = Math.Min( frame / perBlock, blocks - 1 );
			float t = frame - block * perBlock + (f - frame);

			int masks = data + h.I32( blockOffsets + block * 4 ), at = masks + maskSize;
			var pose = new Pose[tracks];
			for ( int i = 0; i < tracks; i++ )
			{
				int quantization = h.U8( masks + i * 4 );
				pose[i].Translation = Vector( h, ref at, t, h.U8( masks + i * 4 + 1 ), quantization & 3, 0 );
				pose[i].Rotation = Rotation( h, ref at, t, h.U8( masks + i * 4 + 2 ), (quantization >> 2) & 15 );
				pose[i].Scale = Vector( h, ref at, t, h.U8( masks + i * 4 + 3 ), quantization >> 6, 1 );
			}
			result.Add( pose );
		}
		return result;
	}

	static int Align( int at, int to ) => (at + to - 1) & -to;

	/// <summary>
	/// A spline's header, { u16 lastControlPoint, u8 degree, u8 knots[lastControlPoint + degree + 2] } in frames. Returns
	/// the knot span holding <paramref name="t"/>, searched on the whole frame like the game does.
	/// </summary>
	static int Header( Packfile h, ref int at, float t, out int degree, out int last, out int knots )
	{
		last = h.U16( at );
		degree = h.U8( at + 2 );
		knots = at + 3;
		at = knots + last + degree + 2;

		int u = (int)t;
		if ( u >= h.U8( knots + last + 1 ) ) return last;
		if ( u <= h.U8( knots ) ) return degree;
		for ( int low = degree, high = last + 1; ; )
		{
			int mid = (low + high) / 2;
			if ( u < h.U8( knots + mid ) ) high = mid;
			else if ( u < h.U8( knots + mid + 1 ) ) return mid;
			else low = mid;
		}
	}

	/// <summary>De Boor's algorithm over the degree + 1 control points ending at <paramref name="span"/>.</summary>
	static System.Numerics.Vector4 Evaluate( Packfile h, Span<System.Numerics.Vector4> d, int degree, int span, int knots, float t )
	{
		for ( int r = 1; r <= degree; r++ )
			for ( int j = degree; j >= r; j-- )
			{
				float lo = h.U8( knots + span - degree + j ), hi = h.U8( knots + span + 1 + j - r );
				float alpha = hi > lo ? (t - lo) / (hi - lo) : 0;
				d[j] = d[j - 1] * (1 - alpha) + d[j] * alpha;
			}
		return d[degree];
	}

	/// <summary>
	/// A position or scale. Mask bits 0-2 make X/Y/Z one float; bits 4-6 make it a spline axis with a float min and max,
	/// whose control points are 8- or 16-bit (quantization 0 or 1) fractions of that range. Other axes keep the default.
	/// </summary>
	static System.Numerics.Vector3 Vector( Packfile h, ref int at, float t, int mask, int quantization, float fallback )
	{
		int degree = 0, last = 0, knots = 0, span = 0;
		if ( (mask & 0xF0) != 0 ) span = Header( h, ref at, t, out degree, out last, out knots );
		at = Align( at, 4 );

		Span<float> value = [fallback, fallback, fallback];
		Span<float> min = stackalloc float[3], max = stackalloc float[3];
		for ( int axis = 0; axis < 3; axis++ )
		{
			if ( (mask & (1 << axis)) != 0 ) { value[axis] = h.F32( at ); at += 4; }
			else if ( (mask & (0x10 << axis)) != 0 ) { min[axis] = h.F32( at ); max[axis] = h.F32( at + 4 ); at += 8; }
		}

		if ( (mask & 0xF0) != 0 )
		{
			if ( quantization > 1 ) throw new NotSupportedException( $"Spline vector quantization {quantization} isn't supported." );
			at = Align( at, 2 );
			int size = quantization + 1, axes = System.Numerics.BitOperations.PopCount( (uint)(mask >> 4) & 7 );
			float range = size == 1 ? 255 : 65535;
			Span<System.Numerics.Vector4> points = stackalloc System.Numerics.Vector4[degree + 1];
			for ( int j = 0; j <= degree; j++ )
			{
				int p = at + (span - degree + j) * size * axes;
				for ( int axis = 0; axis < 3; axis++ )
				{
					if ( (mask & (0x10 << axis)) == 0 ) { points[j][axis] = value[axis]; continue; }
					float q = size == 1 ? h.U8( p ) : h.U16( p );
					points[j][axis] = min[axis] + q / range * (max[axis] - min[axis]);
					p += size;
				}
			}
			var v = Evaluate( h, points, degree, span, knots, t );
			value[0] = v.X; value[1] = v.Y; value[2] = v.Z;
			at += (last + 1) * size * axes;
		}

		at = Align( at, 4 );
		return new( value[0], value[1], value[2] );
	}

	/// <summary>A rotation: a spline of quaternions (mask bits 4-7), one quaternion (bits 0-3) or identity.</summary>
	static System.Numerics.Quaternion Rotation( Packfile h, ref int at, float t, int mask, int quantization )
	{
		// ponytail: only the 40-bit format, the one every Generations animation uses; the exe has five more at 0x181BA18.
		if ( mask != 0 && quantization != 1 ) throw new NotSupportedException( $"Rotation quantization {quantization} isn't supported." );
		var q = System.Numerics.Quaternion.Identity;
		if ( (mask & 0xF0) != 0 )
		{
			int span = Header( h, ref at, t, out int degree, out int last, out int knots );
			Span<System.Numerics.Vector4> points = stackalloc System.Numerics.Vector4[degree + 1];
			for ( int j = 0; j <= degree; j++ )
			{
				var p = Quaternion40( h, at + (span - degree + j) * 5 );
				points[j] = new( p.X, p.Y, p.Z, p.W );
			}
			var v = Evaluate( h, points, degree, span, knots, t );
			q = System.Numerics.Quaternion.Normalize( new( v.X, v.Y, v.Z, v.W ) );
			at += (last + 1) * 5;
		}
		else if ( (mask & 0x0F) != 0 )
		{
			q = Quaternion40( h, at );
			at += 5;
		}
		at = Align( at, 4 );
		return q;
	}

	/// <summary>
	/// 40-bit quaternion (the exe's 0x866800): three 12-bit components, (v - 2047) / (2047 sqrt 2), filling x, y, z, w in
	/// order but skipping the one bits 36-37 name, which is rebuilt as sqrt( 1 - the others² ) and negated if bit 38 is set.
	/// </summary>
	static System.Numerics.Quaternion Quaternion40( Packfile h, int at )
	{
		ulong bits = 0;
		for ( int i = 0; i < 5; i++ ) bits |= (ulong)h.U8( at + i ) << (8 * i);
		int missing = (int)(bits >> 36) & 3;
		Span<float> c = stackalloc float[4];
		float scale = 1 / (MathF.Sqrt( 2 ) * 2047), sum = 0;
		for ( int i = 0, slot = 0; i < 3; i++, slot++ )
		{
			if ( slot == missing ) slot++;
			c[slot] = (((int)(bits >> (12 * i)) & 0xFFF) - 2047) * scale;
			sum += c[slot] * c[slot];
		}
		c[missing] = MathF.Sqrt( MathF.Max( 0, 1 - sum ) ) * ((bits & (1ul << 38)) != 0 ? -1 : 1);
		return new( c[0], c[1], c[2], c[3] );
	}
}
