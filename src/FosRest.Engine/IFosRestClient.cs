namespace FosRest.Engine;

/// <summary>
/// A generated client (<c>TOPdeskClient</c>), as something that can be made for any context - what dependency
/// injection needs to give each connection (a customer's TOPdesk) a client of its own.
/// </summary>
public interface IFosRestClient<TSelf> where TSelf : IFosRestClient<TSelf>
{
    /// <summary>A client calling through <paramref name="context"/>, which it registers its engines in.</summary>
    static abstract TSelf Create(FosRestContext context, IFosRestHost? host = null);

    /// <summary>The engines the client registers: custom engine definitions only, built-in engines need none.</summary>
    static abstract IReadOnlyList<EngineConfig> EngineDefinitions { get; }

    FosRestContext Context { get; }
}
