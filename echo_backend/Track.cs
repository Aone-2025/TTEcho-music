using System.Collections.Generic;

internal class Track
{
	public string Hash = "";

	public string Hash128 = "";

	public string Hash320 = "";

	public string HashFlac = "";

	public string Name = "";

	public string Singer = "";

	public string Album = "";

	public string Cover = "";

	public long AlbumId;

	public long AlbumAudioId;

	public int Duration;

	public string Ext = "";

	public static Track FromJson(Dictionary<string, object> d)
	{
		Track track = new Track();
		if (d == null)
		{
			return track;
		}
		track.Hash = Api.Str(Get(d, "hash")).Trim();
		track.Hash128 = Api.Str(Get(d, "hash128")).Trim();
		track.Hash320 = Api.Str(Get(d, "hash320")).Trim();
		track.HashFlac = Api.Str(Get(d, "hashFlac")).Trim();
		track.Name = Api.Str(Get(d, "name"));
		track.Singer = Api.Str(Get(d, "singer"));
		track.Album = Api.Str(Get(d, "album"));
		track.Cover = Api.Str(Get(d, "cover"));
		track.AlbumId = Api.Num(Get(d, "albumId"));
		track.AlbumAudioId = Api.Num(Get(d, "albumAudioId"));
		track.Duration = (int)Api.Num(Get(d, "duration"));
		track.Ext = Api.Str(Get(d, "ext"));
		return track;
	}

	private static object Get(Dictionary<string, object> d, string k)
	{
		if (!d.TryGetValue(k, out var value))
		{
			return null;
		}
		return value;
	}

	public Dictionary<string, object> ToJson()
	{
		string hash = (Hash128.Length > 0) ? Hash128 : Hash;
		return new Dictionary<string, object>
		{
			["hash"] = hash,
			["hash128"] = hash,
			["hash320"] = Hash320,
			["hashFlac"] = HashFlac,
			["name"] = Name,
			["singer"] = Singer,
			["album"] = Album,
			["cover"] = Cover,
			["albumId"] = AlbumId,
			["albumAudioId"] = AlbumAudioId,
			["duration"] = Duration
		};
	}
}
