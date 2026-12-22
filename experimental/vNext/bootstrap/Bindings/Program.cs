using Puck.Bindings;

// Usage: puck-bindings [--linux <root>] [--all]. Compares what our .puck files declare for calls of Windows and Linux with win32metadata and the C headers,
// as pairs.txt says. <root> is the directory that holds usr/include, `/` on Linux itself and for example //wsl.localhost/Ubuntu on Windows. --all
// also prints what is the same to a call and the results that we do not take. Returns 1 if something differs.
try {
    var root = Locations.Root();
    var (files, headers) = Pairs.Read(Path.Combine(root, "bootstrap", "Bindings", "pairs.txt"));
    var linux = Array.IndexOf(args, "--linux") is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : OperatingSystem.IsLinux() ? "/" : null;
    var compared = files.ConvertAll(f => (Pairs: f, By: new Comparison(new Ours(root, f.Path), f)));
    var (differs, functions, structs, numbers, left) = (0, 0, 0, 0, 0);
    foreach (var system in compared.GroupBy(c => c.Pairs.System)) {
        var wanted = new Wanted();
        foreach (var c in system) {
            c.By.Ask(wanted);
        }
        var sources = Sources(system.Key, wanted, headers[system.Key], linux).ToList();
        if (sources.Count == 0) {
            Console.WriteLine($"{system.Key}: not compared, there are no sources here");
            continue;
        }
        Console.WriteLine($"{system.Key}: {string.Join(" and ", sources.Select(s => $"{s.Source} ({s.Functions.Count} functions, {s.Structs.Count} structs, {s.Constants.Count} constants)"))}");
        foreach (var c in system) {
            foreach (var f in c.By.Run(sources).Where(f => f.Weight is Weight.Differs or Weight.Sign or Weight.Open || args.Contains("--all")).OrderBy(f => f.Weight)) {
                differs += f.Weight == Weight.Differs ? 1 : 0;
                Console.WriteLine($"  {f.Weight.ToString().ToLowerInvariant()} {f.At}: {f.Said}");
            }
            (functions, structs, numbers, left) = (functions + c.By.Functions, structs + c.By.Structs, numbers + c.By.Numbers, left + c.By.Left);
        }
    }
    Console.WriteLine($"compared {functions} functions, {structs} structs and {numbers} numbers; {left} left open; {differs} differ");
    return differs == 0 ? 0 : 1;
} catch (Exception e) when (e is BindingFailure or IOException) {
    Console.Error.WriteLine($"puck-bindings: {e.Message}");
    return 2;
}

static IEnumerable<Model> Sources(string system, Wanted wanted, string[] headers, string? linux) {
    var clang = Locations.Clang();
    var include = string.Concat(headers.Select(h => h.StartsWith('-') ? $"#define {h[1..].Replace('=', ' ')}\n" : $"#include <{h}>\n"));
    var vulkan = Locations.Vulkan() is { } v ? new[] { "-isystem", v } : [];
    if (system == "windows") {
        if (Locations.Metadata() is { Count: > 0 } found) {
            using var metadata = new Metadata(found);
            yield return metadata.Read(wanted);
        }
        if (OperatingSystem.IsWindows() && clang is not null) {
            yield return new Headers(clang, ["--target=x86_64-pc-windows-msvc", .. vulkan], include, "headers").Read(wanted);
        }
    } else if (linux is not null && clang is not null) {
        string[] places = ["-isystem", Path.Combine(linux, "usr/include/x86_64-linux-gnu"), "-isystem", Path.Combine(linux, "usr/include")];
        yield return new Headers(clang, ["--target=x86_64-linux-gnu", "-nostdlibinc", .. places, .. vulkan], include, "headers").Read(wanted);
    }
}
