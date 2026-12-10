using System.Text;
using DeployDotNet.Models;

namespace DeployDotNet.Templates;

/// <summary>
/// nginx reverse proxy as documented by Microsoft for ASP.NET Core, with WebSocket
/// support for Blazor Server / SignalR. The <c>$connection_upgrade</c> map is in
/// /etc/nginx/conf.d/deploydotnet.conf (created by provisioning).
/// </summary>
public static class NginxSiteTemplate
{
    public static string Render(SiteDefinition site)
    {
        var names = string.Join(' ', site.Domains);
        var tls = site.EnableHttps && site.HttpsCertificateIssued;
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

                {{Proxy(site)}}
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

                {{Proxy(site)}}
                }
                """);
        }
        return sb.ToString();
    }

    private static string Proxy(SiteDefinition site) => $$"""
            # Kestrel default MaxRequestBodySize is 30 MB
            client_max_body_size 30m;

            location / {
                proxy_pass         http://127.0.0.1:{{site.InternalPort}};
                proxy_http_version 1.1;
                proxy_set_header   Upgrade $http_upgrade;
                proxy_set_header   Connection $connection_upgrade;
                proxy_set_header   Host $host;
                proxy_cache_bypass $http_upgrade;
                proxy_set_header   X-Forwarded-For $proxy_add_x_forwarded_for;
                proxy_set_header   X-Forwarded-Proto $scheme;
                proxy_set_header   X-Forwarded-Host $host;
                # Blazor Server / SignalR: long-lived connections, no buffering
                proxy_buffering    off;
                proxy_read_timeout 100s;
            }
        """;
}
