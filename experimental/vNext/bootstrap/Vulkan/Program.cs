using System.Text;
using Puck.Vulkan;

// puck-vulkan [vk.xml]: writes src/gpu/vulkan.puck from Khronos's registry and engine.txt. Without a path the registry is the installed SDK's.
try {
    var root = Locations.Root();
    var list = File.ReadAllText(Locations.List(root));
    var path = args.Length > 0 ? args[0] : Locations.Find(Bindings.VersionOf(list)) ?? throw new BindingFailure($"no Vulkan SDK of version {Bindings.VersionOf(list)} is installed; give the path of its vk.xml");
    var version = Registry.HeaderVersion(path);
    if (version != Bindings.VersionOf(list)) {
        throw new BindingFailure($"{path} is version {version}, engine.txt requires {Bindings.VersionOf(list)}");
    }
    var text = Bindings.Write(new Registry(path), list);
    File.WriteAllText(Locations.Written(root), text, new UTF8Encoding(false));
    Console.WriteLine($"wrote {Locations.Written(root)}, {text.Count(c => c == '\n')} lines, from {path}");
    return 0;
} catch (Exception e) when (e is BindingFailure or IOException or System.Xml.XmlException) {
    Console.Error.WriteLine($"puck-vulkan: {e.Message}");
    return 1;
}
