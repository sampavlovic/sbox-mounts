using System;
using System.Buffers.Binary;
using System.Text;

namespace Source1;

/// <summary>
/// A decompressed Titanfall 2 RPak (version 7). Assets point into "pages" by (page index, offset) pairs.
/// Paths are relative to the game's filesystem with '/' separators.
/// </summary>
internal sealed class RPakFile
{
	private const int HeaderSize = 0x58;
	private const int AssetSize = 0x48;

	public readonly record struct PagePtr( int Index, int Offset )
	{
		public bool IsValid => Index >= 0 && Offset >= 0;
	}

	public readonly record struct Asset( ulong Guid, uint Type, int Version, PagePtr Header, PagePtr Cpu, long StarpakOffset, int HeaderSize )
	{
		public int StarpakIndex => StarpakOffset == -1 ? -1 : (int)(StarpakOffset & 0xFFF);
		public long StarpakDataOffset => StarpakOffset & ~0xFFFL;
	}

	public static uint FourCC( string text ) => BinaryPrimitives.ReadUInt32LittleEndian( Encoding.ASCII.GetBytes( text ) );

	public string Path { get; }
	public string[] StarPaks { get; }
	public Asset[] Assets { get; }
	public long Size => _data.Length;
	private readonly byte[] _data;
	private readonly int[] _pages;

	private static void ValidateHeader( string path, ReadOnlySpan<byte> header )
	{
		if ( BinaryPrimitives.ReadUInt32LittleEndian( header ) != FourCC( "RPak" ) )
			throw new InvalidDataException( $"{path}: not an RPak." );
		if ( BinaryPrimitives.ReadUInt16LittleEndian( header[4..] ) != 7 )
			throw new InvalidDataException( $"{path}: unsupported RPak version." );
		var flags = BinaryPrimitives.ReadUInt16LittleEndian( header[6..] );
		if ( (flags & 0x200) != 0 )
			throw new NotSupportedException( $"{path}: Oodle-compressed RPaks are not supported." );
	}

	private static long ReadDecompressedSize( BaseFileSystem fileSystem, string path )
	{
		Span<byte> header = stackalloc byte[HeaderSize];
		using ( var stream = fileSystem.OpenRead( path ) )
			stream.ReadExactly( header );
		ValidateHeader( path, header );
		return BinaryPrimitives.ReadInt64LittleEndian( header[0x28..] );
	}

	/// <summary>Reads and decompresses a pak file, returning it with trailing padding.</summary>
	private static byte[] Load( BaseFileSystem fileSystem, string path )
	{
		byte[] file;
		long length;
		using ( var stream = fileSystem.OpenRead( path ) )
		{
			length = stream.Length;
			file = new byte[length + RTechDecompressor.Padding];
			stream.ReadExactly( file.AsSpan( 0, (int)length ) );
		}

		var header = file.AsSpan( 0, HeaderSize );
		ValidateHeader( path, header );
		var flags = BinaryPrimitives.ReadUInt16LittleEndian( header[6..] );
		var decompressedSize = BinaryPrimitives.ReadInt64LittleEndian( header[0x28..] );
		if ( (flags & 0x100) == 0 )
			return file;
		var data = RTechDecompressor.Decompress( file, length, HeaderSize );
		if ( data.Length - RTechDecompressor.Padding != decompressedSize )
			throw new InvalidDataException( $"{path}: decompressed size mismatch." );
		return data;
	}

	public RPakFile( BaseFileSystem fileSystem, string path )
	{
		Path = path;
		var top = Load( fileSystem, path );
		var span = top.AsSpan();
		int U16( int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( top.AsSpan( offset ) );
		int I32( int offset ) => BinaryPrimitives.ReadInt32LittleEndian( top.AsSpan( offset ) );
		var decompressedSize = BinaryPrimitives.ReadInt64LittleEndian( span[0x28..] );
		var streamingSize = U16( 0x38 );
		var segments = U16( 0x3A );
		var pages = U16( 0x3C );
		var patchCount = U16( 0x3E );
		var pointers = I32( 0x40 );
		var assets = I32( 0x44 );
		var guidRefs = I32( 0x48 );
		var dependencies = I32( 0x4C );
		var externalRefs = I32( 0x50 );
		var externalSize = I32( 0x54 );

		var offset = HeaderSize;
		int patchStreamSize = 0, firstPage = 0;
		var patchLevels = Array.Empty<int>();
		if ( patchCount > 0 )
		{
			patchStreamSize = I32( offset );
			firstPage = I32( offset + 4 );
			offset += 8 + patchCount * 16;
			patchLevels = Enumerable.Range( 0, patchCount ).Select( i => U16( offset + i * 2 ) ).ToArray();
			offset += patchCount * 2;
		}
		StarPaks = Encoding.UTF8.GetString( span.Slice( offset, streamingSize ) )
			.Split( '\0', StringSplitOptions.RemoveEmptyEntries )
			.Select( name => name.Replace( '\\', '/' ) ).ToArray();
		offset += streamingSize;
		offset += segments * 16;
		var pageHeaders = offset;
		offset += pages * 12;
		offset += pointers * 8;
		var assetTable = offset;
		offset += assets * AssetSize;
		offset += guidRefs * 8 + dependencies * 4;
		if ( externalRefs != 0 )
			offset += externalRefs * 4 + externalSize;
		var nonPaged = offset;
		var pageSizes = Enumerable.Range( 0, pages ).Select( i => I32( pageHeaders + i * 12 + 8 ) ).ToArray();

		_pages = new int[pages];
		var end = nonPaged;
		for ( var i = 0; i < pages; i++ )
		{
			_pages[i] = end;
			end += pageSizes[i];
		}

		if ( patchCount == 0 )
		{
			if ( end != decompressedSize )
				throw new InvalidDataException( $"{path}: page data does not fill the pak ({end} of {decompressedSize} bytes)." );
			_data = top;
		}
		else
		{
			// The patch runs over this pak's data and then the older paks', rebuilding every page, starting from the first one
			// this pak carries itself; those come straight after the edit stream and are copied as they are.
			_data = new byte[end + RTechDecompressor.Padding];
			top.AsSpan( 0, nonPaged ).CopyTo( _data );
			var editStream = top.AsSpan( nonPaged, patchStreamSize ).ToArray();
			var patchSegments = CreatePatchSegments( fileSystem, path, top, decompressedSize, patchLevels );
			top = null;
			var ownPages = nonPaged + patchStreamSize;
			var patcher = new RPakPatcher( editStream, patchSegments, ownPages, decompressedSize - ownPages );
			for ( var i = 0; i < pages; i++ )
			{
				var page = (firstPage + i) % pages;
				if ( !patcher.Fill( _data.AsSpan( _pages[page], pageSizes[page] ) ) )
					throw new InvalidDataException( $"{path}: patch stream ended before page {page} was rebuilt." );
			}
		}

		var dataSpan = _data.AsSpan();
		int DataI32( int at ) => BinaryPrimitives.ReadInt32LittleEndian( _data.AsSpan( at ) );

		Assets = new Asset[assets];
		for ( var i = 0; i < assets; i++ )
		{
			var a = assetTable + i * AssetSize;
			Assets[i] = new Asset(
				BinaryPrimitives.ReadUInt64LittleEndian( dataSpan[a..] ),
				BinaryPrimitives.ReadUInt32LittleEndian( dataSpan[(a + 0x44)..] ),
				DataI32( a + 0x40 ),
				new PagePtr( DataI32( a + 0x10 ), DataI32( a + 0x14 ) ),
				new PagePtr( DataI32( a + 0x18 ), DataI32( a + 0x1C ) ),
				BinaryPrimitives.ReadInt64LittleEndian( dataSpan[(a + 0x20)..] ),
				DataI32( a + 0x3C ) );
		}
	}

	/// <summary>
	/// What a patch reads from: this pak's decompressed data, then the data of each pak its header lists, in that order and
	/// without their headers. Older patch levels are decompressed lazily and dropped as the patcher moves past them.
	/// </summary>
	private static RPakPatcher.SourceSegment[] CreatePatchSegments( BaseFileSystem fileSystem, string path, byte[] top, long topSize, int[] patchLevels )
	{
		var name = System.Text.RegularExpressions.Regex.Replace( System.IO.Path.GetFileNameWithoutExtension( path ), @"\(\d+\)$", "" );
		var directory = path[..(path.LastIndexOf( '/' ) + 1)];
		var segments = new RPakPatcher.SourceSegment[1 + patchLevels.Length];
		segments[0] = new( topSize, () => top.AsMemory( 0, (int)topSize ) );
		for ( var i = 0; i < patchLevels.Length; i++ )
		{
			var level = patchLevels[i];
			var olderPath = $"{directory}{name}{(level == 0 ? "" : $"({level:D2})")}.rpak";
			var dataSize = checked((int)(ReadDecompressedSize( fileSystem, olderPath ) - HeaderSize));
			if ( dataSize < 0 )
				throw new InvalidDataException( $"{olderPath}: decompressed size is smaller than the RPak header." );
			segments[1 + i] = new( dataSize, () => Load( fileSystem, olderPath ).AsMemory( HeaderSize, dataSize ) );
		}
		return segments;
	}

	public ReadOnlySpan<byte> Read( PagePtr pointer, int length )
	{
		if ( !pointer.IsValid || pointer.Index >= _pages.Length )
			throw new InvalidDataException( $"{Path}: invalid page pointer {pointer}." );
		return _data.AsSpan( _pages[pointer.Index] + pointer.Offset, length );
	}

	public PagePtr ReadPointer( PagePtr pointer, int offset )
	{
		var span = Read( pointer with { Offset = pointer.Offset + offset }, 8 );
		return new PagePtr( BinaryPrimitives.ReadInt32LittleEndian( span ), BinaryPrimitives.ReadInt32LittleEndian( span[4..] ) );
	}

	public string ReadString( PagePtr pointer )
	{
		if ( !pointer.IsValid )
			return null;
		var start = _pages[pointer.Index] + pointer.Offset;
		var end = Array.IndexOf( _data, (byte)0, start );
		return Encoding.UTF8.GetString( _data, start, end - start );
	}

	/// <summary>
	/// Respawn's asset GUID, as rtech_game.dll hashes a name: four bytes at a time, with '\' read as '/' and case folded by
	/// clearing bit 5 of every byte, each word mixed into the hash by multiplication; the last, partial word and the length
	/// finish it.
	/// </summary>
	public static ulong Guid( string text )
	{
		// Zero-terminated, with room to read the last word whole.
		var bytes = new byte[Encoding.UTF8.GetByteCount( text ) + 4];
		Encoding.UTF8.GetBytes( text, bytes );

		static uint ZeroBytes( uint word ) => (word - 0x01010101u) & ~word & 0x80808080u;
		static ulong Mix( uint word ) => ((ulong)(word & 0xDFDFDFDFu) * 0xFB8C4D96501UL) >> 24;

		ulong hash = 0;
		for ( var offset = 0; ; offset += 4 )
		{
			var word = BinaryPrimitives.ReadUInt32LittleEndian( bytes.AsSpan( offset ) );
			var end = ZeroBytes( word );
			word -= ((ZeroBytes( word ^ 0x5C5C5C5Cu ) >> 7) & 0x01010101u) * (uint)('\\' - '/');
			if ( end != 0 )
			{
				var length = (ulong)(offset + System.Numerics.BitOperations.TrailingZeroCount( end ) / 8);
				var head = (end & (0u - end)) - 1;
				return hash * 0x633D5F1UL + Mix( word & head ) - length * 0xAE502812AA7333UL;
			}
			hash = hash * 0x633D5F1UL + Mix( word );
			hash ^= hash >> 61;
		}
	}
}
