#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest
#:property PublishAot=false

using System.IO.Compression;

// Says what a published browser site weighs, split by what the bytes are for.
//
// `dotnet publish samples/CuiSharp.Gallery -c Release -p:CuiTarget=netwasm -o artifacts/pages`
// writes a directory that *is* the site. This reports its size in the groups a reader cares about
// (the module, its runtime, the fonts, metadata, the page shell) with both the bytes on disk and
// the bytes on the wire — every file gzipped at level 9, which is what a static host serves for
// these types. docs/SIZE.md quotes this tool.
//
//   dotnet run tools/site-size.cs -- artifacts/pages
//   dotnet run tools/site-size.cs -- artifacts/pages --csv artifacts/site-size.csv

return SiteSize.Run(args);

internal static class SiteSize
{
    // One row per group: the suffixes it collects, and the sentence the table prints for it.
    private static readonly (string Name, string[] Suffixes, string Description)[] Groups =
    [
        ("module", ["wasm"], "the gallery, the .NET runtime and CUI, as one wasm module"),
        ("runtime", ["mjs", "js"], "the JS the module is driven by"),
        ("fonts", ["ttf", "otf"], "the faces the page ships for text CUI cannot get from the OS"),
        ("data", ["json", "mts", "type-symbols"], "interop and deployment metadata"),
        ("markup", ["html", "css"], "the page shell"),
        ("other", [], "licences and anything new"),
    ];

    private static string GroupOf(FileInfo file)
    {
        string suffix = file.Extension.TrimStart('.').ToLowerInvariant();
        foreach ((string name, string[] suffixes, _) in Groups)
        {
            if (suffixes.Contains(suffix))
            {
                return name;
            }
        }

        return "other";
    }

    private static long Gzipped(FileInfo file)
    {
        using MemoryStream buffer = new();
        using (GZipStream gzip = new(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            using FileStream source = file.OpenRead();
            source.CopyTo(gzip);
        }

        return buffer.Length;
    }

    internal static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: dotnet run tools/site-size.cs -- <site> [--csv <path>]");
            return 2;
        }

        string site = Path.GetFullPath(args[0]);
        string? csv = null;
        for (int i = 1; i < args.Length - 1; i++)
        {
            if (args[i] == "--csv")
            {
                csv = args[i + 1];
            }
        }

        if (!File.Exists(Path.Combine(site, "index.html")))
        {
            Console.Error.WriteLine($"no index.html in {site}");
            return 1;
        }

        FileInfo[] files = new DirectoryInfo(site)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderBy(file => file.FullName, StringComparer.Ordinal)
            .ToArray();
        Dictionary<string, (int Count, long Raw, long Gzipped)> totals = Groups.ToDictionary(
            group => group.Name,
            _ => (Count: 0, Raw: 0L, Gzipped: 0L),
            StringComparer.Ordinal);
        List<(string Path, string Group, long Raw, long Gzipped)> rows = new(files.Length);
        foreach (FileInfo file in files)
        {
            string group = GroupOf(file);
            long raw = file.Length;
            long packed = Gzipped(file);
            (int Count, long Raw, long Gzipped) running = totals[group];
            totals[group] = (running.Count + 1, running.Raw + raw, running.Gzipped + packed);
            rows.Add((Path.GetRelativePath(site, file.FullName).Replace('\\', '/'), group, raw, packed));
        }

        long rawAll = totals.Values.Sum(value => value.Raw);
        long gzipAll = totals.Values.Sum(value => value.Gzipped);
        Console.WriteLine($"{"group",-8} {"files",5} {"bytes",10} {"gzip",10}  what it is");
        foreach ((string name, _, string description) in Groups)
        {
            (int count, long raw, long packed) = totals[name];
            if (count == 0)
            {
                continue;
            }

            double share = 100.0 * raw / rawAll;
            Console.WriteLine(
                $"{name,-8} {count,5} {raw,10} {packed,10}  {description} ({share:0}% of the tree)");
        }

        Console.WriteLine($"{"total",-8} {files.Length,5} {rawAll,10} {gzipAll,10}");
        Console.WriteLine($"SITE-SIZE files={files.Length} raw={rawAll} gzip={gzipAll}");

        if (csv is not null)
        {
            string full = Path.GetFullPath(csv);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using StreamWriter writer = new(full);
            writer.WriteLine("path,group,bytes,gzip");
            foreach ((string path, string group, long raw, long packed) in rows)
            {
                writer.WriteLine($"{path},{group},{raw},{packed}");
            }

            Console.WriteLine($"wrote {full}");
        }

        return 0;
    }
}
