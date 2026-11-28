using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace HedgehogEngine;

/// <summary>
/// CRI Middleware CPK archive: a big-endian @UTF table of contents over files that are either
/// stored or CRILAYLA compressed.
/// </summary>
public sealed class Cpk : IDisposable
{
	public sealed record Entry( Cpk Cpk, string Path, long Offset, int Size, int ExtractSize )
	{
		public byte[] Read() => Cpk.Read( this );

		/// <summary>A slice of a stored (uncompressed) entry, without reading the rest of it.</summary>
		public byte[] Read( long offset, int size )
		{
			if ( Size != ExtractSize ) throw new InvalidOperationException( $"{Path} is compressed." );
			if ( offset < 0 || offset + size > Size ) throw new ArgumentOutOfRangeException( nameof( offset ) );
			return Cpk.ReadAt( Offset + offset, size );
		}
	}

	// Held open for the archive's lifetime. Reads seek it, so they're serialized on this lock.
	readonly Stream stream;
	readonly object streamLock = new();

	/// <summary>Path of the archive, relative to the filesystem it was opened from.</summary>
	public string FileName { get; }
	public List<Entry> Entries { get; } = new();

	public Cpk( BaseFileSystem fs, string path )
	{
		FileName = path;
		stream = fs.OpenRead( path );
		try
		{
			var header = ReadTable( 0 );
			long toc = header.Long( 0, "TocOffset" );
			long content = header.Long( 0, "ContentOffset" );
			if ( toc == 0 )
				throw new InvalidDataException( $"CPK has no TOC: {path}" );

			// File offsets are relative to whichever of the TOC and content sections comes first.
			long baseOffset = content == 0 ? toc : Math.Min( toc, content );
			var table = ReadTable( toc );
			for ( int row = 0; row < table.Rows; row++ )
			{
				var dir = table.String( row, "DirName" );
				var name = table.String( row, "FileName" );
				int size = (int)table.Long( row, "FileSize" );
				Entries.Add( new Entry( this, string.IsNullOrEmpty( dir ) ? name : $"{dir}/{name}",
					baseOffset + table.Long( row, "FileOffset" ), size, (int)table.Long( row, "ExtractSize", size ) ) );
			}
		}
		catch
		{
			stream.Dispose();
			throw;
		}
	}

	public byte[] Read( Entry entry )
	{
		var raw = ReadAt( entry.Offset, entry.Size );
		if ( entry.Size == entry.ExtractSize )
			return raw;

		var data = Crilayla.Decompress( raw );
		if ( data.Length != entry.ExtractSize )
			throw new InvalidDataException( $"CPK entry {entry.Path} decompressed to {data.Length} bytes, expected {entry.ExtractSize}." );
		return data;
	}

	internal byte[] ReadAt( long offset, int size )
	{
		var buffer = new byte[size];
		lock ( streamLock )
		{
			stream.Position = offset;
			int read = 0;
			while ( read < size )
			{
				int n = stream.Read( buffer.AsSpan( read ) );
				if ( n <= 0 ) throw new EndOfStreamException( $"Unexpected end of {FileName}." );
				read += n;
			}
		}
		return buffer;
	}

	// Every table sits in a 16-byte chunk ("CPK ", "TOC ", ...) whose size field is little-endian.
	UtfTable ReadTable( long offset )
	{
		var chunk = ReadAt( offset, 16 );
		return new UtfTable( ReadAt( offset + 16, (int)BinaryPrimitives.ReadUInt32LittleEndian( chunk.AsSpan( 8 ) ) ) );
	}

	public void Dispose() => stream.Dispose();
}

/// <summary>
/// CRI's columnar @UTF table. Columns are either absent, constant, or stored per row.
/// </summary>
sealed class UtfTable
{
	public int Rows { get; }
	readonly string[] columns;
	readonly object[][] values;
	readonly byte[] buffer;

	public UtfTable( byte[] buffer )
	{
		this.buffer = buffer;
		if ( buffer.Length < 32 || Encoding.ASCII.GetString( buffer, 0, 4 ) != "@UTF" )
			throw new InvalidDataException( "Not a @UTF table (encrypted CPK tables are not supported)." );

		var b = buffer.AsSpan( 8, (int)BinaryPrimitives.ReadUInt32BigEndian( buffer.AsSpan( 4 ) ) );
		int rowsOffset = (int)(U32( b, 0 ) & 0xFFFF); // high half is the table version
		int stringsOffset = (int)U32( b, 4 );
		int dataOffset = (int)U32( b, 8 );
		int columnCount = U16( b, 16 );
		int rowLength = U16( b, 18 );
		Rows = (int)U32( b, 20 );

		var flags = new byte[columnCount];
		var constants = new object[columnCount];
		columns = new string[columnCount];

		int p = 24;
		for ( int c = 0; c < columnCount; c++ )
		{
			flags[c] = b[p++];
			columns[c] = Str( b, stringsOffset, U32( b, p ) );
			p += 4;
			if ( (flags[c] & 0xF0) == 0x30 )
				constants[c] = ReadValue( b, flags[c] & 0xF, ref p, stringsOffset, dataOffset );
		}

		values = new object[Rows][];
		for ( int r = 0; r < Rows; r++ )
		{
			p = rowsOffset + r * rowLength;
			values[r] = new object[columnCount];
			for ( int c = 0; c < columnCount; c++ )
			{
				values[r][c] = (flags[c] & 0xF0) switch
				{
					0x50 => ReadValue( b, flags[c] & 0xF, ref p, stringsOffset, dataOffset ),
					0x30 => constants[c],
					_ => null,
				};
			}
		}
	}

	object Get( int row, string column )
	{
		int c = Array.IndexOf( columns, column );
		return c < 0 ? null : values[row][c];
	}

	public long Long( int row, string column, long fallback = 0 ) => Get( row, column ) is long v ? v : fallback;
	public string String( int row, string column ) => Get( row, column ) as string;

	/// <summary>A blob column's bytes (CSB banks nest whole tables and audio in them), or null.</summary>
	public byte[] Blob( int row, string column ) =>
		Get( row, column ) is (long offset, uint size) && size > 0 ? buffer.AsSpan( (int)offset + 8, (int)size ).ToArray() : null;

	/// <summary>The row whose <paramref name="column"/> equals <paramref name="value"/>, or -1.</summary>
	public int Find( string column, string value )
	{
		for ( int r = 0; r < Rows; r++ )
			if ( String( r, column ) == value ) return r;
		return -1;
	}

	static object ReadValue( ReadOnlySpan<byte> b, int type, ref int p, int stringsOffset, int dataOffset )
	{
		object v;
		switch ( type )
		{
			case 0: case 1: v = (long)b[p]; p += 1; break;
			case 2: case 3: v = (long)U16( b, p ); p += 2; break;
			case 4: case 5: v = (long)U32( b, p ); p += 4; break;
			case 6: case 7: v = (long)BinaryPrimitives.ReadUInt64BigEndian( b[p..] ); p += 8; break;
			case 8: v = BinaryPrimitives.ReadSingleBigEndian( b[p..] ); p += 4; break;
			case 0xA: v = Str( b, stringsOffset, U32( b, p ) ); p += 4; break;
			case 0xB: v = ((long)U32( b, p ) + dataOffset, U32( b, p + 4 )); p += 8; break; // (offset into the table, size)
			default: throw new InvalidDataException( $"Unknown @UTF column type {type}." );
		}
		return v;
	}

	static uint U32( ReadOnlySpan<byte> b, int o ) => BinaryPrimitives.ReadUInt32BigEndian( b[o..] );
	static ushort U16( ReadOnlySpan<byte> b, int o ) => BinaryPrimitives.ReadUInt16BigEndian( b[o..] );

	static string Str( ReadOnlySpan<byte> b, int stringsOffset, uint offset )
	{
		var s = b[(stringsOffset + (int)offset)..];
		return Encoding.ASCII.GetString( s[..s.IndexOf( (byte)0 )] );
	}
}

/// <summary>
/// CRILAYLA: an LZ77 variant whose bitstream and output both run backwards from the end, with the
/// first 0x100 bytes of the file stored raw after the compressed block.
/// </summary>
static class Crilayla
{
	public static byte[] Decompress( byte[] input )
	{
		if ( input.Length < 0x110 || Encoding.ASCII.GetString( input, 0, 8 ) != "CRILAYLA" )
			throw new InvalidDataException( "Not a CRILAYLA stream." );

		int rawSize = BinaryPrimitives.ReadInt32LittleEndian( input.AsSpan( 8 ) );
		int headerOffset = BinaryPrimitives.ReadInt32LittleEndian( input.AsSpan( 12 ) );
		if ( 0x10L + headerOffset + 0x100 > input.Length )
			throw new InvalidDataException( "CRILAYLA header is out of range." );

		var output = new byte[0x100 + rawSize];
		Array.Copy( input, 0x10 + headerOffset, output, 0, 0x100 );

		int inPos = 0x10 + headerOffset - 1;
		int pool = 0, left = 0;
		uint Bits( int count )
		{
			uint v = 0;
			while ( count > 0 )
			{
				if ( left == 0 )
				{
					if ( inPos < 0x10 ) throw new InvalidDataException( "CRILAYLA stream is truncated." );
					pool = input[inPos--];
					left = 8;
				}
				int take = Math.Min( left, count );
				v = (v << take) | (uint)((pool >> (left - take)) & ((1 << take) - 1));
				left -= take;
				count -= take;
			}
			return v;
		}

		ReadOnlySpan<int> lengthBits = [2, 3, 5, 8];
		int end = output.Length - 1, written = 0;
		while ( written < rawSize )
		{
			if ( Bits( 1 ) == 0 )
			{
				output[end - written++] = (byte)Bits( 8 );
				continue;
			}

			int reference = end - written + (int)Bits( 13 ) + 3;
			int length = 3, level = 0;
			for ( ; level < lengthBits.Length; level++ )
			{
				uint more = Bits( lengthBits[level] );
				length += (int)more;
				if ( more != (1u << lengthBits[level]) - 1 ) break;
			}
			if ( level == lengthBits.Length )
			{
				uint more;
				do { more = Bits( 8 ); length += (int)more; } while ( more == 255 );
			}
			for ( int i = 0; i < length && written < rawSize; i++ )
				output[end - written++] = output[reference--];
		}
		return output;
	}
}
