using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using V3 = System.Numerics.Vector3;

namespace FoxEngine.Formats;

/// <summary>
/// Collision geometry: a model's .geom, or a level block's .geoms (same layout, already in world space).
/// <code>
/// header:  u32 magic, u32 first chunk (0x20), u32 file size
/// chunk:   +0x20 u32 next chunk (relative, 0 = last), +0x30 node { u32 type hash, .., +0xC u32 data offset, +0x10 u32 size }
/// group:   0x20 bytes { u8 0, u8, u16, u32, u32, u32 vertex table, u32 first record, u32 root, u64 attributes }, all
///          relative to the group, listed until a byte other than 0. A node of type 0xBE9A4BB7 starts its data with
///          the groups, the other type (0x10AF9A0C) with a 0x90 byte header whose +0x1C is the offset of the groups
/// records: BVH from the first record to the vertex table: 0x40 byte boxes (type 4) and polygon leaves (type 2:
///          0x20 header with u8 count at +3, then { u16 index[4], u16 flags }, padded to 16). A polygon is a triangle
///          when its last index repeats its first
/// table:   { u32 count, u32 inline, .., +0x10 u32 vertex offset, .., +0x18 u32 model offset }. Inline vertices are
///          float4s at table + 0x10 + offset, count - 1 of them. Otherwise they are the positions of the .fmdl mesh
///          whose position data starts at the model offset
/// </code>
/// Group attributes are collision category bits. Bit 2 (always with bit 31) is on the coarse collision characters
/// move against, the rest (bits 1, 6-13, 18...) is what bullets, the camera and sight lines hit.
/// </summary>
internal static class GeomFile
{
	const uint Magic = 0x0C013644;
	const ulong CharacterCollision = 1 << 2;

	/// <summary>Character collision as one triangle soup in Fox space. Only inline groups, the rest need the model.</summary>
	public static (List<V3> Vertices, List<int> Indices) ReadCharacterCollision( byte[] data )
	{
		var vertices = new List<V3>();
		var indices = new List<int>();
		var d = data.AsSpan();
		if ( d.Length < 0x20 || BinaryPrimitives.ReadUInt32LittleEndian( d ) != Magic )
			throw new InvalidDataException( "Not a geom file" );

		int U32( int at ) => BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( at ) );

		for ( int chunk = U32( 4 ), guard = 0; chunk > 0 && chunk + 0x48 <= d.Length && guard < 4096; guard++ )
		{
			int node = chunk + 0x30, offset = U32( node + 0xC );
			if ( offset != 0 )
			{
				int groups = node + offset;
				if ( BinaryPrimitives.ReadUInt32LittleEndian( d[node..] ) != 0xBE9A4BB7 )
					groups += U32( groups + 0x1C );

				for ( int g = groups; g + 0x20 <= d.Length && d[g] == 0; g += 0x20 )
				{
					if ( (BinaryPrimitives.ReadUInt64LittleEndian( d[(g + 0x18)..] ) & CharacterCollision) == 0 )
						continue;

					int table = g + U32( g + 0xC );
					if ( U32( table + 4 ) == 0 )
						continue;

					int first = vertices.Count, count = U32( table ) - 1, at = table + 0x10 + U32( table + 0x10 );
					for ( int v = 0; v < count; v++ )
					{
						var p = d[(at + v * 16)..];
						vertices.Add( new V3( BinaryPrimitives.ReadSingleLittleEndian( p ), BinaryPrimitives.ReadSingleLittleEndian( p[4..] ), BinaryPrimitives.ReadSingleLittleEndian( p[8..] ) ) );
					}

					// The group's records run from its first record to its vertex table, or for a group whose table
					// sits after every group's records, on for its byte size
					int r = g + U32( g + 0x10 ), end = r + BinaryPrimitives.ReadUInt16LittleEndian( d[(g + 2)..] );
					if ( table > r ) end = Math.Min( end, table );
					while ( r < end )
					{
						if ( d[r] == 4 ) { r += 0x40; continue; }
						if ( d[r] != 2 ) throw new InvalidDataException( $"Unknown geom record {d[r]} at {r:x}" );

						int polygons = d[r + 3];
						for ( int p = 0; p < polygons; p++ )
						{
							var face = d[(r + 0x20 + p * 10)..];
							int a = BinaryPrimitives.ReadUInt16LittleEndian( face ), b = BinaryPrimitives.ReadUInt16LittleEndian( face[2..] );
							int c = BinaryPrimitives.ReadUInt16LittleEndian( face[4..] ), e = BinaryPrimitives.ReadUInt16LittleEndian( face[6..] );
							if ( Math.Max( Math.Max( a, b ), Math.Max( c, e ) ) >= count )
								throw new InvalidDataException( $"Geom polygon index out of range at {r:x}" );

							indices.Add( first + a ); indices.Add( first + b ); indices.Add( first + c );
							if ( e != a ) { indices.Add( first + a ); indices.Add( first + c ); indices.Add( first + e ); }
						}

						r += (0x20 + polygons * 10 + 15) & ~15;
					}
				}
			}

			int next = U32( chunk + 0x20 );
			chunk = next == 0 ? 0 : chunk + next;
		}

		return (vertices, indices);
	}
}
