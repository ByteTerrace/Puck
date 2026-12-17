using Puck.Cli;

return await CliHost.RunAsync(args: args, invoke: static arguments => {
    // Install the platform allocator before a verb owns storage. Only this image boots Worlds.
    _ = Puck.Memory.Allocator.Current;
    WorldsRoot.Start();
    return PuckRootCommand.InvokeAsync(args: arguments);
});
