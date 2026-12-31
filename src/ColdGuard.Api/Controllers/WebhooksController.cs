using ColdGuard.Application;
using ColdGuard.Application.Contracts;
using ColdGuard.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ColdGuard.Api.Controllers;

/// <summary>Push delivery of alert events to other systems.</summary>
[ApiController]
[Route("api/webhooks")]
[Authorize(Policy = Policies.Admin)]
[Produces("application/json")]
public sealed class WebhooksController(WebhookService webhooks) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<WebhookDto>> List(CancellationToken ct) => webhooks.ListAsync(ct);

    /// <summary>Register a receiver. The response contains the signing secret once; store it on the receiver.</summary>
    [HttpPost]
    [ProducesResponseType<CreateWebhookResponse>(201)]
    public async Task<ActionResult<CreateWebhookResponse>> Create(CreateWebhookRequest request, CancellationToken ct)
    {
        var created = await webhooks.CreateAsync(request, ct);
        return Created($"/api/webhooks/{created.Webhook.Id}", created);
    }

    [HttpPut("{id:int}")]
    public Task<WebhookDto> Update(int id, UpdateWebhookRequest request, CancellationToken ct) => webhooks.UpdateAsync(id, request, ct);

    /// <summary>Recent delivery attempts for a receiver.</summary>
    [HttpGet("{id:int}/deliveries")]
    public Task<IReadOnlyList<DeliveryView>> Deliveries(int id, CancellationToken ct) => webhooks.ListDeliveriesAsync(id, ct);
}
