using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ModuleContracts.Inbox;

internal sealed class ChoiceFixture
{
    public Dictionary<long, InboxChoiceRequest> Requests { get; } = [];
    public Dictionary<long, PublishChoiceRequest> Drafts { get; } = [];
    public bool FailResolve { get; set; }
    public bool FailPublish { get; set; }
    public bool FailReplyAfterStore { get; set; }
    public void Map(WebApplication app)
    {
        app.MapPost("/v1/requests", (PublishChoiceRequest draft) =>
        {
            if (FailPublish) return Results.StatusCode(503);
            var existing = Drafts.SingleOrDefault(item => item.Value.ExternalId == draft.ExternalId);
            if (existing.Value is not null) return JsonSerializer.Serialize(existing.Value) == JsonSerializer.Serialize(draft)
                ? Results.Ok(Requests[existing.Key]) : Results.Conflict();
            if (draft.Options.Count is < 1 or > 32) return Results.BadRequest();
            var id = Requests.Count + 1L;
            Drafts[id] = draft;
            var request = new InboxChoiceRequest(id, draft.ExternalId, "pending", null); Requests[id] = request;
            return Results.Json(request, statusCode: 201);
        });
        app.MapGet("/v1/requests", (string? status, long? after) =>
        {
            var list = Requests.Values.Where(item => item.Id > (after ?? 0) && (status is null || item.Status == status)).OrderBy(item => item.Id).ToArray();
            return Results.Ok(new { items = list.Take(1), nextAfter = list.Length > 1 ? (long?)list[0].Id : null });
        });
        app.MapPost("/v1/requests/{id:long}/reply", (long id, JsonElement body) =>
        {
            if (!Requests.TryGetValue(id, out var request)) return Results.NotFound();
            var optionId = body.GetProperty("optionId").GetString()!;
            if (!Drafts[id].Options.Any(option => option.Id == optionId)) return Results.BadRequest();
            if (request.Reply?.OptionId != optionId && request.Status != "pending") return Results.Conflict();
            Requests[id] = request with { Status = "answered", Reply = new(optionId, null, "consumerApi") };
            if (FailReplyAfterStore) { FailReplyAfterStore = false; return Results.StatusCode(503); }
            return Results.Ok(Requests[id]);
        });
        app.MapPost("/v1/requests/{id:long}/resolve", (long id, JsonElement body) =>
        {
            if (FailResolve) { FailResolve = false; return Results.StatusCode(503); }
            var request = Requests[id]; var optionId = body.GetProperty("optionId").GetString(); var outcome = body.GetProperty("outcome").GetString()!;
            if (request.Reply?.OptionId != optionId || request.Status is not ("answered" or "applied" or "rejected")) return Results.Conflict();
            Requests[id] = request with { Status = outcome }; return Results.Ok(Requests[id]);
        });
        app.MapPost("/v1/requests/{id:long}/cancel", (long id) =>
        {
            var request = Requests[id]; if (request.Status is "applied" or "rejected") return Results.Conflict();
            Requests[id] = request with { Status = "cancelled" }; return Results.Ok(Requests[id]);
        });
    }
}
