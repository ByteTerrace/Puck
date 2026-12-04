using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>
/// Resolves the <see cref="WorldInstance"/> a console invocation addresses. The desktop's implementation
/// (<c>Puck.World</c>) always answers the boot row; a hosted implementation answers the row the session's own tag
/// bound it to. Every moved command module reaches its target row through this seam instead of an injected
/// <see cref="WorldServer"/> singleton, so the same module runs unchanged whether one row exists or many.
/// </summary>
public interface IWorldConsoleAuthority : ICommandAuthority {
    bool ICommandAuthority.IsOperator(CommandContext context) => TryResolve(context, out var instance, out _) && instance.Server.Grants.IsOperator(context.Principal);
    /// <summary>Resolves the row this invocation addresses.</summary>
    /// <param name="context">The invocation's context — carries the acting session's identity.</param>
    /// <param name="instance">The resolved row, on success.</param>
    /// <param name="refusal">The refusal reason, on failure.</param>
    /// <returns><see langword="true"/> when a row was resolved.</returns>
    bool TryResolve(CommandContext context, out WorldInstance instance, out string refusal);
    /// <summary>Resolves a running row by name, for a read-back that carries a trailing <c>instance:&lt;name&gt;</c>
    /// token (<see cref="WorldArgs.InstanceTokenPrefix"/>). A console bound to one row names no other.</summary>
    /// <param name="context">The invocation's context.</param>
    /// <param name="name">The instance's name.</param>
    /// <param name="instance">The resolved row, on success.</param>
    /// <param name="refusal">The refusal reason, on failure.</param>
    /// <returns><see langword="true"/> when a running row answers to the name.</returns>
    bool TryResolveNamed(CommandContext context, string name, out WorldInstance instance, out string refusal) {
        instance = null!;
        refusal = "this console addresses one world";

        return false;
    }
    /// <summary>Returns the view this invocation reads the resolved row's state through: the document as its acting
    /// principal may read it. Every console read-back of state values reaches the row through this one member.</summary>
    /// <param name="context">The invocation's context — carries the acting session's identity.</param>
    /// <param name="instance">The row <see cref="TryResolve"/> resolved.</param>
    /// <returns>The acting principal's view; the operator's reads the live document whole.</returns>
    WorldStateReadView ReadView(CommandContext context, WorldInstance instance) => WorldStateReadView.Of(
        reader: context.Principal,
        server: instance.Server
    );
}
/// <summary>Shared resolve-and-echo helper every moved command module's handler opens with.</summary>
public static class WorldConsoleAuthorityExtensions {
    /// <summary>Acquires the addressed world's authority only for a registry-admitted operator invocation.</summary>
    public static bool TryResolveOperator(this IWorldConsoleAuthority authority, OperatorContext context, string verb,
        out WorldOperatorAuthority world, out CommandResult error) {
        if (!authority.TryResolveInstance(context.Invocation, verb, out var instance, out error)) {
            world = null!;
            return false;
        }
        world = instance.Server.AcquireOperatorAuthority(context);
        error = default;
        return true;
    }

    /// <summary>Resolves this invocation's row and hands back its <see cref="WorldServer"/> directly — the shape
    /// every moved handler that reads or mutates through the server (rather than through <c>IServerLink</c>) needs.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="server">The resolved row's server, on success.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when a row was resolved.</returns>
    public static bool TryResolveServer(this IWorldConsoleAuthority authority, CommandContext context, string verb, out WorldServer server, out CommandResult error) {
        var resolved = authority.TryResolveInstance(
            context: context,
            error: out error,
            instance: out var instance,
            verb: verb
        );

        server = (resolved ? instance.Server : null!);

        return resolved;
    }
    /// <summary>Resolves this invocation's row whole — the shape every handler that reads the row and then writes to it
    /// needs, so the write goes back through that row's own <see cref="WorldInstance.SubmissionLink"/>.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="instance">The resolved row, on success.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when a row was resolved.</returns>
    public static bool TryResolveInstance(this IWorldConsoleAuthority authority, CommandContext context, string verb, out WorldInstance instance, out CommandResult error) {
        if (!authority.TryResolve(
            context: context,
            instance: out instance,
            refusal: out var refusal
        )) {
            error = CommandResult.Error(output: $"[{verb}: refused ({refusal})]");

            return false;
        }

        error = default;

        return true;
    }
    /// <summary>Resolves the row an invocation addresses: the running row a trailing <c>instance:&lt;name&gt;</c> token
    /// names, else this invocation's row. Every verb that takes the trailing token resolves through this one member.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="args">The invocation's wire arguments, a trailing instance token included.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="count">The arguments before any instance token.</param>
    /// <param name="instance">The resolved row, on success.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when a row was resolved.</returns>
    public static bool TryResolveInstance(this IWorldConsoleAuthority authority, CommandContext context, in WireArgs args, string verb, out int count, out WorldInstance instance, out CommandResult error) {
        if (!authority.TryResolveInstanceToken(args: in args, context: context, count: out count, error: out error, named: out var named, verb: verb)) {
            instance = null!;
            return false;
        }
        if (named is null) {
            return authority.TryResolveInstance(context: context, error: out error, instance: out instance, verb: verb);
        }
        instance = named;
        return true;
    }
    /// <summary>Resolves only an invocation's trailing <c>instance:&lt;name&gt;</c> token: the running row it names, or
    /// <see langword="null"/> when the line carries none. The one parse of the token every console verb shares; a verb
    /// whose untokened default is not this invocation's row (a seat's routed world, every running row) reads the
    /// <see langword="null"/> itself, and every other verb goes through <see cref="TryResolveInstance(IWorldConsoleAuthority, CommandContext, in WireArgs, string, out int, out WorldInstance, out CommandResult)"/>.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="args">The invocation's wire arguments, a trailing instance token included.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="count">The arguments before any instance token.</param>
    /// <param name="named">The row the token names, or <see langword="null"/> when there is no token.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when there is no token or it names a running row.</returns>
    public static bool TryResolveInstanceToken(this IWorldConsoleAuthority authority, CommandContext context, in WireArgs args, string verb, out int count, out WorldInstance? named, out CommandResult error) {
        count = args.Count;
        named = null;
        error = default;
        if ((count == 0) || !WorldArgs.IsInstanceToken(token: args[(count - 1)])) {
            return true;
        }
        count--;
        if (!WorldArgs.TryParseInstanceName(error: out var parseError, name: out var name, token: args[count], verb: verb)) {
            error = parseError!.Value;
            return false;
        }
        if (!authority.TryResolveNamed(context: context, instance: out var instance, name: name, refusal: out var refusal)) {
            error = CommandResult.Error(output: $"[{verb}: {refusal}]");
            return false;
        }
        named = instance;
        return true;
    }
    /// <summary>Resolves this invocation's row and hands back the link a console submits to it through
    /// (<see cref="WorldInstance.SubmissionLink"/>) — the shape every handler that submits without reading the row first
    /// opens with, so a submission never reaches another row than the one addressed.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="link">The resolved row's submission link, on success.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when a row was resolved.</returns>
    public static bool TryResolveLink(this IWorldConsoleAuthority authority, CommandContext context, string verb, out IServerLink link, out CommandResult error) {
        var resolved = authority.TryResolveInstance(
            context: context,
            error: out error,
            instance: out var instance,
            verb: verb
        );

        link = (resolved ? instance.SubmissionLink : null!);

        return resolved;
    }
    /// <summary>Resolves the row a read-back addresses and hands back the view its acting principal reads it through: the
    /// running row a trailing <c>instance:&lt;name&gt;</c> token names, else this invocation's row.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="args">The invocation's wire arguments, a trailing instance token included.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="count">The arguments before any instance token.</param>
    /// <param name="view">The acting principal's view, on success.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when a row was resolved.</returns>
    public static bool TryResolveReadView(this IWorldConsoleAuthority authority, CommandContext context, in WireArgs args, string verb, out int count, out WorldStateReadView view, out CommandResult error) {
        if (!authority.TryResolveInstance(args: in args, context: context, count: out count, error: out error, instance: out var instance, verb: verb)) {
            view = null!;
            return false;
        }
        view = authority.ReadView(context: context, instance: instance);
        return true;
    }
    /// <summary>Resolves this invocation's row and hands back the view its acting principal reads that row's state
    /// through — the shape every read-back of state values opens with, in place of the server itself.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="view">The acting principal's view, on success.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when a row was resolved.</returns>
    public static bool TryResolveReadView(this IWorldConsoleAuthority authority, CommandContext context, string verb, out WorldStateReadView view, out CommandResult error) {
        if (!authority.TryResolveInstance(
            context: context,
            instance: out var instance,
            verb: verb,
            error: out error
        )) {
            view = null!;

            return false;
        }

        view = authority.ReadView(
            context: context,
            instance: instance
        );
        error = default;

        return true;
    }
    /// <summary>Validates that no arguments were passed, then resolves the invocation's row and hands back its
    /// <see cref="WorldServer"/> directly — the shape zero-argument query and inspection commands open with.</summary>
    /// <param name="authority">The authority to resolve against.</param>
    /// <param name="context">The invocation's context.</param>
    /// <param name="args">The invocation's wire arguments.</param>
    /// <param name="verb">The calling verb's name, for the refusal echo.</param>
    /// <param name="server">The resolved row's server, on success.</param>
    /// <param name="error">The inline refusal echo, on failure.</param>
    /// <returns><see langword="true"/> when no arguments were supplied and a row was resolved.</returns>
    public static bool TryResolveServerWithoutArguments(this IWorldConsoleAuthority authority, CommandContext context, in WireArgs args, string verb, out WorldServer server, out CommandResult error) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: verb
        ) is { } refusal) {
            server = null!;
            error = refusal;

            return false;
        }

        return authority.TryResolveServer(
            context: context,
            error: out error,
            server: out server,
            verb: verb
        );
    }
    /// <summary>Creates an unbindable wire command that validates zero arguments, resolves the server, and outputs the result of <paramref name="describe"/>.</summary>
    public static CommandDefinition CreateServerQueryCommand(
        this IWorldConsoleAuthority authority,
        string name,
        string description,
        Func<WorldServer, WorldRecipientView, string> describe
    ) =>
        CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            description: description,
            handler: (context, args) => {
                if (!authority.TryResolveServerWithoutArguments(
                    args: in args,
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: name
                )) {
                    return error;
                }

                return new CommandResult(Output: describe(server, server.ReadView(context)));
            },
            name: name
        );
    /// <summary>Creates an unbindable wire command that validates at most one argument (its single declared form), resolves the server, and outputs the result of <paramref name="describe"/>.</summary>
    public static CommandDefinition CreateOptionalFilterCommand(
        this IWorldConsoleAuthority authority,
        CommandForms forms,
        string description,
        Func<string?, WorldServer, WorldRecipientView, string> describe
    ) =>
        CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            description: description,
            forms: forms,
            handler: (context, args) => {
                if (args.Count > 1) {
                    return forms.Refuse(got: args[1].ToString());
                }

                if (!authority.TryResolveServer(
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: forms.Verb
                )) {
                    return error;
                }

                return new CommandResult(Output: describe(
                    ((args.Count == 1)
                        ? args[0].ToString()
                        : null),
                    server, server.ReadView(context)
                ));
            },
            name: forms.Verb
        );
}
