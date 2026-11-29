using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace FoxEngine.Formats;

/// <summary>
/// Minimal CityHash64, ported from Google's CityHash (MIT License, Copyright (c) 2011 Google, Inc.).
/// Only the 64-bit variants used by MGSV hashing are implemented.
/// </summary>
internal static class CityHash
{
	const ulong k0 = 0xc3a5c85c97cb3127UL;
	const ulong k1 = 0xb492b66fbe98f273UL;
	const ulong k2 = 0x9ae16a3b2f90404fUL;
	const ulong k3 = 0xc949d7c7509e6557UL;
	const ulong kMul = 0x9ddfea08eb382d69UL;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static ulong Rotate( ulong val, int shift )
	{
		return shift == 0 ? val : (val >> shift) | (val << (64 - shift));
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static ulong ShiftMix( ulong val )
	{
		return val ^ (val >> 47);
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static ulong Hash128to64( ulong u, ulong v )
	{
		// Murmur-inspired hashing.
		ulong a = (u ^ v) * kMul;
		a ^= (a >> 47);
		ulong b = (v ^ a) * kMul;
		b ^= (b >> 47);
		b *= kMul;
		return b;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static ulong Fetch64( ReadOnlySpan<byte> data ) => BinaryPrimitives.ReadUInt64LittleEndian( data );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static uint Fetch32( ReadOnlySpan<byte> data ) => BinaryPrimitives.ReadUInt32LittleEndian( data );

	// CityHash v1.0.3 (what Fox Engine uses), not v1.1 - they differ for inputs <= 64 bytes.
	static ulong HashLen0to16( ReadOnlySpan<byte> s )
	{
		int len = s.Length;
		if ( len > 8 )
		{
			ulong a = Fetch64( s );
			ulong b = Fetch64( s.Slice( len - 8 ) );
			return HashLen16( a, Rotate( b + (ulong)len, len ) ) ^ b;
		}
		if ( len >= 4 )
		{
			ulong a = Fetch32( s );
			return HashLen16( (ulong)len + (a << 3), Fetch32( s.Slice( len - 4 ) ) );
		}
		if ( len > 0 )
		{
			byte a = s[0];
			byte b = s[len >> 1];
			byte c = s[len - 1];
			uint y = (uint)a + ((uint)b << 8);
			uint z = (uint)len + ((uint)c << 2);
			return ShiftMix( y * k2 ^ z * k3 ) * k2;
		}

		return k2;
	}

	static ulong HashLen17to32( ReadOnlySpan<byte> s )
	{
		int len = s.Length;
		ulong a = Fetch64( s ) * k1;
		ulong b = Fetch64( s.Slice( 8 ) );
		ulong c = Fetch64( s.Slice( len - 8 ) ) * k2;
		ulong d = Fetch64( s.Slice( len - 16 ) ) * k0;
		return HashLen16( Rotate( a - b, 43 ) + Rotate( c, 30 ) + d, a + Rotate( b ^ k3, 20 ) - c + (ulong)len );
	}

	static ulong HashLen33to64( ReadOnlySpan<byte> s )
	{
		int len = s.Length;
		ulong z = Fetch64( s.Slice( 24 ) );
		ulong a = Fetch64( s ) + ((ulong)len + Fetch64( s.Slice( len - 16 ) )) * k0;
		ulong b = Rotate( a + z, 52 );
		ulong c = Rotate( a, 37 );
		a += Fetch64( s.Slice( 8 ) );
		c += Rotate( a, 7 );
		a += Fetch64( s.Slice( 16 ) );
		ulong vf = a + z;
		ulong vs = b + Rotate( a, 31 ) + c;
		a = Fetch64( s.Slice( 16 ) ) + Fetch64( s.Slice( len - 32 ) );
		z = Fetch64( s.Slice( len - 8 ) );
		b = Rotate( a + z, 52 );
		c = Rotate( a, 37 );
		a += Fetch64( s.Slice( len - 24 ) );
		c += Rotate( a, 7 );
		a += Fetch64( s.Slice( len - 16 ) );
		ulong wf = a + z;
		ulong ws = b + Rotate( a, 31 ) + c;
		ulong r = ShiftMix( (vf + ws) * k2 + (wf + vs) * k0 );
		return ShiftMix( r * k0 + vs ) * k2;
	}

	static (ulong, ulong) WeakHashLen32WithSeeds( ReadOnlySpan<byte> s, ulong a, ulong b )
	{
		ulong w = Fetch64( s );
		ulong x = Fetch64( s.Slice( 8 ) );
		ulong y = Fetch64( s.Slice( 16 ) );
		ulong z = Fetch64( s.Slice( 24 ) );
		a += w;
		b = Rotate( b + a + z, 21 );
		ulong c = a;
		a += x;
		a += y;
		b += Rotate( a, 44 );
		return (a + z, b + c);
	}

	public static ulong CityHash64( ReadOnlySpan<byte> s )
	{
		int len = s.Length;
		if ( len <= 32 )
		{
			if ( len <= 16 ) return HashLen0to16( s );
			return HashLen17to32( s );
		}
		if ( len <= 64 ) return HashLen33to64( s );

		// For strings over 64 bytes we hash the end first, and then as we loop we keep 56 bytes of state.
		ulong x = Fetch64( s.Slice( len - 40 ) );
		ulong y = Fetch64( s.Slice( len - 16 ) ) + Fetch64( s.Slice( len - 56 ) );
		ulong z = Hash128to64( Fetch64( s.Slice( len - 48 ) ) + (ulong)len, Fetch64( s.Slice( len - 24 ) ) );
		(var vFirst, var vSecond) = WeakHashLen32WithSeeds( s.Slice( len - 64 ), (ulong)len, z );
		(var wFirst, var wSecond) = WeakHashLen32WithSeeds( s.Slice( len - 32 ), y + k1, x );
		x = x * k1 + Fetch64( s );

		int remaining = (len - 1) & ~63;
		int offset = 0;
		while ( remaining > 0 )
		{
			x = Rotate( x + y + vFirst + Fetch64( s.Slice( offset + 8 ) ), 37 ) * k1;
			y = Rotate( y + vSecond + Fetch64( s.Slice( offset + 48 ) ), 42 ) * k1;
			x ^= wSecond;
			y += vFirst + Fetch64( s.Slice( offset + 40 ) );
			z = Rotate( z + wFirst, 33 ) * k1;
			(vFirst, vSecond) = WeakHashLen32WithSeeds( s.Slice( offset ), vSecond * k1, x + wFirst );
			(wFirst, wSecond) = WeakHashLen32WithSeeds( s.Slice( offset + 32 ), z + wSecond, y + Fetch64( s.Slice( offset + 16 ) ) );
			( z, x ) = ( x, z );
			offset += 64;
			remaining -= 64;
		}

		return HashLen16( HashLen16( vFirst, wFirst ) + ShiftMix( y ) * k1 + z,
			HashLen16( vSecond, wSecond ) + x );
	}

	static ulong HashLen16( ulong u, ulong v )
	{
		return Hash128to64( u, v );
	}

	public static ulong CityHash64WithSeeds( ReadOnlySpan<byte> s, ulong seed0, ulong seed1 )
	{
		return HashLen16( CityHash64( s ) - seed0, seed1 );
	}
}
