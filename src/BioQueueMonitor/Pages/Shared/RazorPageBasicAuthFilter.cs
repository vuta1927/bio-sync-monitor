using BioQueueMonitor.Configuration;
using BioQueueMonitor.Web.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BioQueueMonitor.Web.Pages;

/// <summary>
/// Applies the same HTTP Basic auth as `/api/*` to every Razor Page. Pages route through MVC's
/// filter pipeline, not the Minimal API request-delegate pipeline
/// <see cref="BasicAuthEndpointFilter"/> (an <see cref="IEndpointFilter"/>) was built for — its
/// <see cref="IEndpointFilter.InvokeAsync"/> only needs an <see cref="HttpContext"/> and a
/// continuation, so this adapter drives that same filter (parsing, constant-time compare,
/// `WWW-Authenticate` challenge, actor stash — all unchanged) through a synthesized
/// <see cref="EndpointFilterInvocationContext"/> instead of re-implementing any of it.
/// Registered once via `RazorPagesOptions.Conventions.ConfigureFilter` so no page route can be
/// added later without auth, mirroring the `/api` group-level filter.
/// </summary>
internal sealed class RazorPageBasicAuthFilter : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(
        PageHandlerExecutingContext context,
        PageHandlerExecutionDelegate next)
    {
        var settingsOptions = context.HttpContext.RequestServices.GetRequiredService<IOptions<SettingsOptions>>();
        var innerFilter = new BasicAuthEndpointFilter(settingsOptions);
        var invocationContext = EndpointFilterInvocationContext.Create(context.HttpContext);

        var result = await innerFilter.InvokeAsync(invocationContext, _ => ValueTask.FromResult<object?>(null));
        if (result is IResult httpResult)
        {
            await httpResult.ExecuteAsync(context.HttpContext);
            context.Result = new EmptyResult();
            return;
        }

        await next();
    }
}
