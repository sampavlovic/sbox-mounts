using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FoxEngine.Formats;

/// <summary>
/// QAR entry hash layout (GzsTool): [63..51] extension type id, [50] meta flag, [49..0] path hash.
/// </summary>
internal static class FoxHashing
{
	const ulong PathMask = 0x3FFFFFFFFFFFFUL;
	const ulong PathAndMetaMask = (1UL << 51) - 1;
	const ulong MetaFlag = 0x4000000000000UL;

	static readonly Dictionary<ulong, string> HashNameDictionary = new();

	static readonly string[] FileExtensions =
	[
		"1.ftexs", "1.nav2", "2.ftexs", "3.ftexs", "4.ftexs", "5.ftexs", "6.ftexs",
		"ag.evf", "aia", "aib", "aibc", "aig", "aigc", "aim", "aip", "ait", "atsh",
		"bnd", "bnk", "cc.evf", "clo", "csnav", "dat", "des", "dnav", "dnav2",
		"eng.lng", "ese", "evb", "evf", "fag", "fage", "fago", "fagp", "fagx",
		"fclo", "fcnp", "fcnpx", "fdes", "fdmg", "ffnt", "fmdl", "fmdlb", "fmtt",
		"fnt", "fova", "fox", "fox2", "fpk", "fpkd", "fpkl", "frdv", "fre.lng",
		"frig", "frt", "fsd", "fsm", "fsml", "fsop", "fstb", "ftex", "fv2", "fx.evf",
		"fxp", "gani", "geom", "ger.lng", "gpfp", "grxla", "grxoc", "gskl", "htre",
		"info", "ita.lng", "jpn.lng", "json", "lad", "ladb", "lani", "las", "lba",
		"lng", "lpsh", "lua", "mas", "mbl", "mog", "mtar", "mtl", "nav2", "nta",
		"obr", "obrb", "param", "parts", "path", "pftxs", "ph", "phep", "phsd",
		"por.lng", "qar", "rbs", "rdb", "rdf", "rnav", "rus.lng", "sad", "sand",
		"sani", "sbp", "sd.evf", "sdf", "sim", "simep", "snav", "spa.lng", "spch",
		"sub", "subp", "tgt", "tre2", "txt", "uia", "uif", "uig", "uigb", "uil",
		"uilb", "utxl", "veh", "vfx", "vfxbin", "vfxdb", "vnav", "vo.evf", "vpc",
		"wem", "wmv", "xml"
	];

	static readonly Dictionary<ulong, string> ExtensionsById = FileExtensions.ToDictionary( HashExtension );
	static readonly Dictionary<string, ulong> IdsByExtension = ExtensionsById.ToDictionary( x => x.Value, x => x.Key );

	static ulong HashExtension( string extension ) => HashFileName( extension, removeExtension: false ) & 0x1FFF;

	/// <summary>
	/// Loads a GzsTool style dictionary (one "/Assets/..." path per line, extension optional).
	/// </summary>
	public static void LoadDictionary( IEnumerable<string> lines )
	{
		foreach ( var line in lines )
		{
			var text = line.Trim();
			if ( text.Length == 0 )
				continue;

			HashNameDictionary.TryAdd( HashFileName( text ) & PathMask, text );
		}
	}

	/// <summary>
	/// Hash of a file that shares <paramref name="hash"/>'s path but has a different extension (e.g. ftex -> 1.ftexs).
	/// </summary>
	public static ulong WithExtension( ulong hash, string extension )
	{
		return (IdsByExtension.GetValueOrDefault( extension ) << 51) | (hash & PathAndMetaMask);
	}

	/// <summary>
	/// QAR hash of a full path with extension, e.g. "/Assets/tpp/.../x_bsm.ftex".
	/// </summary>
	public static ulong PathHash( string path )
	{
		var dot = path.IndexOf( '.' );
		var extension = dot < 0 ? "" : path[(dot + 1)..];
		return (IdsByExtension.GetValueOrDefault( extension ) << 51) | HashFileName( path );
	}

	public static string GetFileName( ulong hash )
	{
		var pathHash = hash & PathMask;
		if ( !HashNameDictionary.TryGetValue( pathHash, out var path ) )
			path = $"/Assets/hash/{pathHash:x}";
		else
		{
			var dot = path.IndexOf( '.' );
			if ( dot >= 0 ) path = path[..dot];
		}

		return ExtensionsById.TryGetValue( hash >> 51, out var ext ) ? $"{path}.{ext}" : $"{path}._unknown";
	}

	/// <summary>
	/// Fox StrCode64, used for names inside files (fmdl material/texture roles, etc).
	/// </summary>
	public static ulong StrCode64( string text )
	{
		ulong seed1 = text.Length > 0 ? ((ulong)text[0] << 16) + (ulong)text.Length : 0;
		return CityHash.CityHash64WithSeeds( Encoding.UTF8.GetBytes( text + "\0" ), 0x9ae16a3b2f90404f, seed1 ) & 0xFFFFFFFFFFFF;
	}

	public static ulong HashFileName( string text, bool removeExtension = true )
	{
		if ( removeExtension )
		{
			var index = text.IndexOf( '.' );
			if ( index >= 0 )
				text = text[..index];
		}

		bool metaFlag = true;
		const string assetsConstant = "/Assets/";
		if ( text.StartsWith( assetsConstant, StringComparison.Ordinal ) )
		{
			text = text[assetsConstant.Length..];
			metaFlag = text.StartsWith( "tpptest", StringComparison.Ordinal );
		}

		text = text.TrimStart( '/' );

		const ulong seed0 = 0x9ae16a3b2f90404f;
		Span<byte> seed1Bytes = stackalloc byte[sizeof( ulong )];
		for ( int i = text.Length - 1, j = 0; i >= 0 && j < sizeof( ulong ); i--, j++ )
			seed1Bytes[j] = (byte)text[i];

		ulong seed1 = BitConverter.ToUInt64( seed1Bytes );
		ulong hash = CityHash.CityHash64WithSeeds( Encoding.UTF8.GetBytes( text ), seed0, seed1 ) & PathMask;

		return metaFlag ? hash | MetaFlag : hash;
	}
}
