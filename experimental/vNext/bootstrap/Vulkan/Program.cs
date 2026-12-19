using System.Text;
using Puck.Vulkan;

// puck-vulkan [vk.xml]: writes src/gpu/vulkan.puck from Khronos's registry and engine.txt. Without a path the registry is the installed SDK's.
try {
    var root = Place.Root();
    var list = File.ReadAllText(Place.List(root));
    var path = args.Length > 0 ? args[0] : Place.Find(Bindings.VersionOf(list)) ?? throw new BindingFailure($"no Vulkan SDK of version {Bindings.VersionOf(list)} is installed; give the path of its vk.xml");
    var text = Bindings.Write(new Registry(path), list);
    File.WriteAllText(Place.Written(root), text, new UTF8Encoding(false));
    Console.WriteLine($"wrote {Place.Written(root)}, {text.Count(c => c == '\n')} lines, from {path}");
    return 0;
} catch (Exception e) when (e is BindingFailure or IOException) {
    Console.Error.WriteLine($"puck-vulkan: {e.Message}");
    return 1;
}
