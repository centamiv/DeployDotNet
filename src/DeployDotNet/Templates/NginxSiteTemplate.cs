using System.Text;
using DeployDotNet.Models;
using DeployDotNet.Providers;

namespace DeployDotNet.Templates;

/// <summary>
/// nginx virtual host: TLS and domains here, what goes to the app from the site's provider. The
/// <c>$connection_upgrade</c> map (WebSocket) is in /etc/nginx/conf.d/deploydotnet.conf, created by provisioning.
/// </summary>
public static class NginxSiteTemplate
{
    public static string Render(SiteDefinition site)
    {
        var names = string.Join(' ', site.Domains);
        var tls = site.EnableHttps && site.HttpsCertificateIssued;
        var body = SiteProviders.For(site).NginxServerBody(site);
        if (site.Access is { } access) body = Protection(site, access) + "\n\n" + body;
        var sb = new StringBuilder();
        sb.AppendLine("# Managed by DeployDotNet - do not edit by hand, changes will be overwritten.");

        if (tls)
        {
            sb.AppendLine($$"""
                server {
                    listen 80;
                    listen [::]:80;
                    server_name {{names}};
                    location / {
                        return 301 https://$host$request_uri;
                    }
                }

                server {
                    listen 443 ssl http2;
                    listen [::]:443 ssl http2;
                    server_name {{names}};

                    ssl_certificate     /etc/letsencrypt/live/{{site.Name}}/fullchain.pem;
                    ssl_certificate_key /etc/letsencrypt/live/{{site.Name}}/privkey.pem;
                    ssl_protocols TLSv1.2 TLSv1.3;
                    ssl_prefer_server_ciphers off;
                    ssl_session_cache shared:SSL:10m;
                    ssl_session_timeout 1d;
                    ssl_session_tickets off;

                {{body}}
                }
                """);
        }
        else
        {
            sb.AppendLine($$"""
                server {
                    listen 80;
                    listen [::]:80;
                    server_name {{names}};

                {{body}}
                }
                """);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Basic authentication for the whole server block. Without the password file nginx refuses every
    /// request, so a half-finished setup never leaves the site open. "off" is a special value of auth_basic;
    /// a location may set it too (see Reverb).
    /// </summary>
    private static string Protection(SiteDefinition site, AccessProtection access)
    {
        var body = """
                set $dd_access "Restricted";
            """;
        if (access.OpenPaths.Count > 0)
        {
            // $uri is decoded and normalized: /open/../private does not match.
            var paths = string.Join('|', access.OpenPaths.Select(p => p.Replace(".", "\\.")));
            body += "\n" + $$"""
                    if ($uri ~ "^(?:{{paths}})(?:/|$)") { set $dd_access off; }
                """;
        }
        return body + "\n" + $"""
                auth_basic           $dd_access;
                auth_basic_user_file {site.AccessFilePath};
            """;
    }
}
