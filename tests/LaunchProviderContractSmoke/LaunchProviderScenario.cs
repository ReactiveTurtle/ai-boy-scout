using TodoGraph.Api.Applications;

sealed record LaunchProviderScenario(string PluginId, ApplicationLaunchComponent[] Components, string[] InitialComponents,
    string[] ExpectedComponents, LaunchSelectionCase[] AcceptedSelections, string[]?[] RejectedSelections, string[] RejectedDirectories,
    bool RejectMainCheckout = false, string[]? IndependentComponents = null);
