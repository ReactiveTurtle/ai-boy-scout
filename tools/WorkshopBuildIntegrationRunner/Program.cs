using TodoGraph.Api.Workshop;

if (args is not [var input]) throw new ArgumentException("Expected one host-owned command envelope, not arbitrary paths or commands.");
return await WorkshopBuildIntegrationProcess.ExecuteAsync(input, CancellationToken.None);
