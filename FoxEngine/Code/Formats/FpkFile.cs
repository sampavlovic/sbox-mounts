using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FoxEngine.Formats;

/// <summary>
/// FPK/FPKD package. Uncompressed, names stored as plain strings before the file data.
/// </summary>
internal static class FpkFile
{
	public readonly record struct Entry( string Path, int Offset, int Size );

	/// <summary>
	/// Reads only the header and name table, so it's cheap on a forward-only (decrypting/inflating) stream.
	/// </summary>
	public static List<Entry> ReadEntries( Stream stream )
	{
		var header = new byte[48];
		stream.ReadExactly( header );
		if ( !header.AsSpan( 0, 6 ).SequenceEqual( "foxfpk"u8 ) )
			throw new InvalidDataException( "Not an FPK file" );

		int count = BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 36 ) );
		var table = new byte[48 + count * 48];
		header.CopyTo( table, 0 );
		stream.ReadExactly( table, 48, count * 48 );

		// Entry: { u32 offset, pad, u32 size, pad, u32 nameOffset, pad, u32 nameLength, pad, md5[16] }
		int end = table.Length;
		for ( int i = 0; i < count; i++ )
		{
			var e = table.AsSpan( 48 + i * 48 );
			end = Math.Max( end, BinaryPrimitives.ReadInt32LittleEndian( e[16..] ) + BinaryPrimitives.ReadInt32LittleEndian( e[24..] ) );
		}

		var all = new byte[end];
		table.CopyTo( all, 0 );
		stream.ReadExactly( all, table.Length, end - table.Length );

		var entries = new List<Entry>( count );
		for ( int i = 0; i < count; i++ )
		{
			var e = all.AsSpan( 48 + i * 48 );
			var name = Encoding.ASCII.GetString( all, BinaryPrimitives.ReadInt32LittleEndian( e[16..] ), BinaryPrimitives.ReadInt32LittleEndian( e[24..] ) );
			entries.Add( new Entry( name, BinaryPrimitives.ReadInt32LittleEndian( e ), BinaryPrimitives.ReadInt32LittleEndian( e[8..] ) ) );
		}

		return entries;
	}

	public static byte[] ReadEntry( Stream stream, Entry entry )
	{
		// Forward-only stream, so we inflate everything before the entry; fine for typical fpk sizes
		var buffer = new byte[entry.Offset + entry.Size];
		stream.ReadExactly( buffer );
		return buffer[entry.Offset..];
	}
}
