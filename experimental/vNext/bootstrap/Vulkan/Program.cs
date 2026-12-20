using System.Text;
using Puck.Vulkan;

// Usage: puck-vulkan [vk.xml]. Generates src/gpu/vulkan.puck from Khronos's vk.xml (default: installed SDK) and engine.txt.
try {
    var root = Locations.Root();
    var list = File.ReadAllText(Locations.List(root));
    var path = args.Length > 0 ? args[0] : Locations.Find(Bindings.VersionOf(list)) ?? throw new BindingFailure($"No matching Vulkan registry found. Pass the path to `vk.xml` for header version `{Bindings.VersionOf(list)}`.");
    var version = Registry.HeaderVersion(path);
    if (version != Bindings.VersionOf(list)) {
        throw new BindingFailure($"Registry `{path}` has header version `{version}`, but `engine.txt` requires `{Bindings.VersionOf(list)}`");
    }
    var text = Bindings.Write(new Registry(path), list);
    File.WriteAllText(Locations.Written(root), text, new UTF8Encoding(false));
    Console.WriteLine($"wrote {Locations.Written(root)}, {text.Count(c => c == '\n')} lines, from {path}");
    return 0;
} catch (Exception e) when (e is BindingFailure or IOException or System.Xml.XmlException) {
    Console.Error.WriteLine($"puck-vulkan: {e.Message}");
    return 1;
}
