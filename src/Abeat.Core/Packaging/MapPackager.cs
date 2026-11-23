using System.IO.Compression;
using Abeat.Core.Analysis;
using Abeat.Core.Formats;
using Abeat.Core.Model;

namespace Abeat.Core.Packaging;

public static class MapPackager
{
    /// <summary>Writes a complete, playable map folder (copying audio and cover from the analysis dir)
    /// and optionally a zip next to it for BeatSaver/ArcViewer. audio=false leaves the song out (the web
    /// app keeps one copy of it per song and adds it when a zip is downloaded).</summary>
    public static string Write(MapSet map, SongAnalysis a, string outputFolder, bool zip, bool audio = true)
    {
        // drop difficulties from earlier runs that are no longer part of the map
        if (Directory.Exists(outputFolder))
            foreach (var f in Directory.EnumerateFiles(outputFolder, "*.dat")) File.Delete(f);
        MapWriter.WriteFolder(map, outputFolder);
        if (audio) CopyIfNeeded(Path.Combine(a.Directory, a.Audio.File), Path.Combine(outputFolder, map.SongFile));
        CopyIfNeeded(Path.Combine(a.Directory, a.Cover), Path.Combine(outputFolder, map.CoverFile));
        if (!zip) return outputFolder;

        string zipPath = outputFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".zip";
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var output = File.Create(zipPath);
        Zip(Directory.EnumerateFiles(outputFolder).Select(f => (Path.GetFileName(f), f)), output);
        return zipPath;
    }

    /// <summary>A map zip of these files (name in the map, file on disk). Audio and images are stored as they
    /// are (already compressed), the .dat files deflated.</summary>
    public static void Zip(IEnumerable<(string Name, string Path)> files, Stream output)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var (name, path) in files)
            archive.CreateEntryFromFile(path, name, Path.GetExtension(name).ToLowerInvariant() is ".dat" or ".json"
                ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
    }

    public static byte[] Zip(IEnumerable<(string Name, string Path)> files)
    {
        using var ms = new MemoryStream();
        Zip(files, ms);
        return ms.ToArray();
    }

    static void CopyIfNeeded(string src, string dst)
    {
        if (!File.Exists(src)) return;
        if (Path.GetFullPath(src) == Path.GetFullPath(dst)) return;
        File.Copy(src, dst, overwrite: true);
    }

    /// <summary>File-system safe folder name like BeatSaver's "Artist - Title".</summary>
    public static string FolderName(MapSet map)
    {
        string name = string.IsNullOrWhiteSpace(map.SongAuthor) ? map.SongName : $"{map.SongAuthor} - {map.SongName}";
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "map" : name.Trim();
    }
}
