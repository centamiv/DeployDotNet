namespace DeployDotNet.Models;

/// <summary>Server-wide services that sites can use. Names match DatabaseKind where they overlap.</summary>
public enum ServiceKind
{
    PostgreSql,
    MariaDb,
    SqlServer,
    Redis,
}

/// <summary>An installable version. <see cref="Id"/> is what the install script receives.</summary>
public sealed record ServiceVersion(string Id, string Label);

/// <summary>What the status script found on the server.</summary>
public sealed record ServiceState(ServiceKind Kind, bool Installed, string? Version, string? Source, string? State)
{
    public bool Active => State == "active";
}
