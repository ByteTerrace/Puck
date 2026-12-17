using Puck.Cli;

// Source text and JSON lines must survive the host console's code page.
Console.OutputEncoding = System.Text.Encoding.UTF8;
return await CliHost.RunAsync(args: args, invoke: ToolsRoot.InvokeAsync);
