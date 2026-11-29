using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FoxEngine.Formats;

/// <summary>
/// FTEX texture header. Pixel data lives in chunked mips, either inside the .ftex itself (file 0) or in sibling .N.ftexs files.
/// A cube map's mip entries describe its first face; the other five follow it in the same file.
/// </summary>
internal sealed class FtexFile
{
	public short PixelFormat { get; private set; }
	public int Width { get; private set; }
	public int Height { get; private set; }
	public int Depth { get; private set; }

	/// <summary>Flags at 0x1C: 1 always, 2 sRGB (colour maps), 4 cube map, 8 normal map.</summary>
	public uint TextureType { get; private set; }

	public bool IsCube => (TextureType & 4) != 0;
	public List<FtexMipMapInfo> MipMaps { get; } = new();

	public static FtexFile Read( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 64 || BinaryPrimitives.ReadUInt32LittleEndian( data ) != 0x58455446 ) // "FTEX"
			throw new InvalidDataException( "Not an FTEX file" );

		var file = new FtexFile
		{
			PixelFormat = BinaryPrimitives.ReadInt16LittleEndian( data[8..] ),
			Width = BinaryPrimitives.ReadUInt16LittleEndian( data[10..] ),
			Height = BinaryPrimitives.ReadUInt16LittleEndian( data[12..] ),
			Depth = BinaryPrimitives.ReadUInt16LittleEndian( data[14..] ),
			TextureType = BinaryPrimitives.ReadUInt32LittleEndian( data[0x1C..] ),
		};

		int mipCount = data[16];
		for ( int i = 0; i < mipCount; i++ )
		{
			var m = data[(64 + i * 16)..];
			file.MipMaps.Add( new FtexMipMapInfo(
				Offset: BinaryPrimitives.ReadInt32LittleEndian( m ),
				DecompressedSize: BinaryPrimitives.ReadInt32LittleEndian( m[4..] ),
				Index: m[12],
				FtexsFileNumber: m[13],
				ChunkCount: BinaryPrimitives.ReadInt16LittleEndian( m[14..] ) ) );
		}

		return file;
	}

	/// <summary>
	/// Decompresses one mip into <paramref name="output"/> (<see cref="FtexMipMapInfo.DecompressedSize"/> bytes).
	/// <paramref name="file"/> is the .ftex (file number 0) or the matching .N.ftexs.
	/// </summary>
	public static void ReadMip( FtexMipMapInfo mip, byte[] file, Span<byte> output )
	{
		int written = 0;

		for ( int i = 0; i < mip.ChunkCount; i++ )
		{
			var entry = file.AsSpan( mip.Offset + i * 8 );
			int compressedSize = BinaryPrimitives.ReadUInt16LittleEndian( entry );
			int decompressedSize = BinaryPrimitives.ReadUInt16LittleEndian( entry[2..] );
			uint location = BinaryPrimitives.ReadUInt32LittleEndian( entry[4..] );
			int offset = mip.Offset + (int)(location & 0x7FFFFFFF);

			// Top bit marks a stored chunk. Equal sizes don't: a deflated chunk can land exactly on its inflated size
			if ( (location & 0x80000000) != 0 )
			{
				file.AsSpan( offset, compressedSize ).CopyTo( output[written..] );
				written += compressedSize;
				continue;
			}

			using var zlib = Zlib.Inflate( new MemoryStream( file, offset, compressedSize ) );
			zlib.ReadExactly( output.Slice( written, decompressedSize ) );
			written += decompressedSize;
		}

		if ( written != output.Length )
			throw new InvalidDataException( $"Mip {mip.Index} decompressed to {written} bytes, expected {output.Length}" );
	}

	/// <summary>
	/// Decompresses one mip of all six cube faces (+X, -X, +Y, -Y, +Z, -Z) into <paramref name="output"/>, one after another.
	/// Each face is its chunk table and chunks, padded to 16 bytes from the table, then a copy of the next face's table
	/// ahead of the table itself.
	/// </summary>
	public static void ReadCubeMip( FtexMipMapInfo mip, byte[] file, Span<byte> output )
	{
		for ( int face = 0; face < 6; face++ )
		{
			ReadMip( mip, file, output.Slice( face * mip.DecompressedSize, mip.DecompressedSize ) );

			int end = 0;
			for ( int i = 0; i < mip.ChunkCount; i++ )
			{
				var entry = file.AsSpan( mip.Offset + i * 8 );
				end = Math.Max( end, (int)(BinaryPrimitives.ReadUInt32LittleEndian( entry[4..] ) & 0x7FFFFFFF) + BinaryPrimitives.ReadUInt16LittleEndian( entry ) );
			}

			mip = mip with { Offset = mip.Offset + ((end + 15) & ~15) + mip.ChunkCount * 8 };
		}
	}
}

internal readonly record struct FtexMipMapInfo( int Offset, int DecompressedSize, byte Index, byte FtexsFileNumber, short ChunkCount );
