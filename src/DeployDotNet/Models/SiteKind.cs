namespace DeployDotNet.Models;

/// <summary>What a site is built with. Each kind has its own <c>ISiteProvider</c>.</summary>
public enum SiteKind
{
    /// <summary>ASP.NET Core / Blazor. The default: manifests written before 1.5 have no kind.</summary>
    DotNet,

    /// <summary>Laravel (PHP) served by FrankenPHP.</summary>
    Laravel,
}
