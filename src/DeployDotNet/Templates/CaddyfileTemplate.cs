using DeployDotNet.Models;

namespace DeployDotNet.Templates;

/// <summary>
/// FrankenPHP configuration of a Laravel site in classic mode. TLS, HTTP/2 and the public ports belong
/// to nginx: FrankenPHP serves plain HTTP on loopback. The admin API is off because any local user,
/// other sites included, could use it to replace the configuration.
/// </summary>
public static class CaddyfileTemplate
{
    public static string Render(SiteDefinition site) => $$"""
        # Managed by DeployDotNet - do not edit by hand, changes will be overwritten.
        {
        	admin off
        	auto_https off
        	persist_config off
        	grace_period 20s
        	frankenphp {
        		max_threads auto
        	}
        }

        http://:{{site.InternalPort}} {
        	bind 127.0.0.1
        	root * {{site.CurrentPath}}/public
        	encode zstd br gzip
        	php_server {
        		try_files {path} index.php
        	}
        }

        """;
}
