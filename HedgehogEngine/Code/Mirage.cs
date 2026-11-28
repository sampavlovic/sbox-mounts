using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace HedgehogEngine;

/// <summary>
/// The big-endian container Generations uses for .model, .material, .texset... A 0x18-byte header
/// ({ u32 size, u32 version, u32 offsetTable, u32 root, ... }) then data whose pointers are relative to the root.
/// </summary>
readonly struct Mirage
{
	public readonly byte[] Data;
	public readonly int Version;
	public readonly int Root;

	public Mirage( byte[] data )
	{
		if ( data.Length < 0x18 || (data[0] & 0x80) != 0 )
			throw new InvalidDataException( "Not a Generations-era Hedgehog Engine file." );
		Data = data;
		Version = I32( 4 );
		Root = I32( 12 );
	}

	public int I32( int at ) => BinaryPrimitives.ReadInt32BigEndian( Data.AsSpan( at ) );
	public ushort U16( int at ) => BinaryPrimitives.ReadUInt16BigEndian( Data.AsSpan( at ) );
	public float F32( int at ) => BinaryPrimitives.ReadSingleBigEndian( Data.AsSpan( at ) );
	public Vector3 Vec3( int at ) => new( F32( at ), F32( at + 4 ), F32( at + 8 ) );
	public Vector4 Vec4( int at ) => new( F32( at ), F32( at + 4 ), F32( at + 8 ), F32( at + 12 ) );

	/// <summary>Follows the root-relative offset stored at <paramref name="at"/>.</summary>
	public int Ptr( int at ) => Root + I32( at );

	public string Str( int at ) => Encoding.ASCII.GetString( Data, at, Array.IndexOf( Data, (byte)0, at ) - at );
}
