namespace Puck.Commands;

/// <summary>Optional lifecycle seam for a mutable <see cref="IInputBindings"/>. The <see cref="InputRouter"/>
/// subscribes so a profile swap first turns affected held commands into deterministic cancellations and retires
/// cached resolutions of the old immutable binding lists.</summary>
public interface IInputBindingsReloadSource {
    /// <summary>Raised immediately before bindings are replaced.</summary>
    /// <remarks>A slot value scopes the replacement to that logical player. <see langword="null"/> means the
    /// resolver is replacing bindings for every slot it owns.</remarks>
    event Action<int?> Reloading;
    /// <summary>Raised after a slot's active binding context changes within the current compiled profile, so the
    /// <see cref="InputRouter"/> keeps held actions the new context still binds (<see cref="IInputBindings.Binds"/>)
    /// and cancels only those it no longer binds.</summary>
    event Action<int>? ContextChanged {
        add { }
        remove { }
    }
}
