using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace HedgehogEngine;

/// <summary>
/// A Hedgehog Engine archive split across <c>name.ar.00</c>, <c>name.ar.01</c>... with its file list in
/// <c>name.arl</c>. Splits are only decompressed once something inside them is loaded.
/// </summary>
public sealed class Archive( string path, Cpk.Entry[] splits, IEnumerable<string> names )
{
	/// <summary>CPK path without the .ar extension, e.g. <c>Packed/ghz200/ghz200</c>.</summary>
	public string Path { get; } = path;

	/// <summary>Every file in the archive, from its .arl.</summary>
	public HashSet<string> Names { get; } = new( names, StringComparer.OrdinalIgnoreCase );

	readonly Dictionary<string, (int Split, int Offset, int Size)> index = new( StringComparer.OrdinalIgnoreCase );
	readonly WeakReference<byte[]>[] cache = new WeakReference<byte[]>[splits.Length];
	int scanned;

	public byte[] Read( string name ) => TryRead( name ) ?? throw new FileNotFoundException( $"{name} is not in {Path}.ar" );

	public byte[] TryRead( string name )
	{
		lock ( index )
		{
			while ( !index.ContainsKey( name ) && scanned < splits.Length )
			{
				var data = Split( scanned );
				foreach ( var (file, offset, size) in Entries( data ) )
					index.TryAdd( file, (scanned, offset, size) );
				scanned++;
			}
			if ( !index.TryGetValue( name, out var e ) )
				return null;
			return Split( e.Split ).AsSpan( e.Offset, e.Size ).ToArray();
		}
	}

	// ponytail: weak cache, so the textures a model pulls in right after it don't re-inflate the split; LRU if GC churn shows up.
	byte[] Split( int i )
	{
		if ( cache[i] is { } weak && weak.TryGetTarget( out var data ) )
			return data;
		data = splits[i].Read();
		cache[i] = new WeakReference<byte[]>( data );
		return data;
	}

	/// <summary>
	/// Reads the files of one .ar: a 16-byte header, then entries of
	/// { u32 entrySize, u32 dataSize, u32 dataOffset, u64 timestamp, char name[] } each followed by their data.
	/// </summary>
	public static IEnumerable<(string Name, int Offset, int Size)> Entries( byte[] data )
	{
		if ( data.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 4 ) ) != 0x10 )
			throw new InvalidDataException( "Not a Hedgehog Engine .ar archive." );

		for ( int p = 16; p + 20 <= data.Length; )
		{
			int entrySize = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( p ) );
			int dataSize = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( p + 4 ) );
			int dataOffset = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( p + 8 ) );
			if ( entrySize <= 0 ) yield break;
			yield return (CString( data, p + 20 ), p + dataOffset, dataSize);
			p += entrySize;
		}
	}

	static string CString( byte[] data, int offset ) =>
		Encoding.ASCII.GetString( data, offset, Array.IndexOf( data, (byte)0, offset ) - offset );

	/// <summary>
	/// File names from an .arl:"ARL2", u32 split count, u32 split sizes, then length-prefixed names.
	/// </summary>
	public static List<string> ReadList( byte[] data )
	{
		if ( data.Length < 8 || Encoding.ASCII.GetString( data, 0, 4 ) != "ARL2" )
			throw new InvalidDataException( "Not an ARL2 archive list." );

		var names = new List<string>();
		for ( int p = 8 + 4 * BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( 4 ) ); p < data.Length; )
		{
			int length = data[p++];
			names.Add( Encoding.ASCII.GetString( data, p, length ) );
			p += length;
		}
		return names;
	}
}
