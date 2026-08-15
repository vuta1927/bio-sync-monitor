using Npgsql;

namespace BioQueueMonitor.Data;

internal static class PostgresConnectionString
{
    public static string Normalize(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return WithPoolDefaults(new NpgsqlConnectionStringBuilder(value)).ConnectionString;
        }

        var uri = new Uri(value);
        var credentials = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = credentials.Length == 2 ? Uri.UnescapeDataString(credentials[1]) : string.Empty,
        };
        ApplyQueryOptions(builder, uri.Query);
        return WithPoolDefaults(builder).ConnectionString;
    }

    private static void ApplyQueryOptions(NpgsqlConnectionStringBuilder builder, string query)
    {
        foreach (var option in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = option.Split('=', 2);
            var key = Decode(pair[0]);
            var value = pair.Length == 2 ? Decode(pair[1]) : string.Empty;
            ApplyQueryOption(builder, key, value);
        }
    }

    private static void ApplyQueryOption(NpgsqlConnectionStringBuilder builder, string key, string value)
    {
        switch (key.ToLowerInvariant())
        {
            case "sslmode": builder.SslMode = ParseSslMode(value); break;
            case "sslrootcert": builder.RootCertificate = value; break;
            case "sslcert": builder.SslCertificate = value; break;
            case "sslkey": builder.SslKey = value; break;
            case "sslpassword": builder.SslPassword = value; break;
            case "target_session_attrs": builder.TargetSessionAttributes = ParseTargetSession(value); break;
            case "passfile": builder.Passfile = value; break;
            case "krbsrvname": builder.KerberosServiceName = value; break;
            default: builder[ToNpgsqlKeyword(key)] = value; break;
        }
    }

    private static string Decode(string value) =>
        Uri.UnescapeDataString(value.Replace('+', ' '));

    private static string ToNpgsqlKeyword(string key) => key.ToLowerInvariant() switch
    {
        "connect_timeout" => "Timeout",
        _ => key.Replace('_', ' '),
    };

    private static NpgsqlConnectionStringBuilder WithPoolDefaults(NpgsqlConnectionStringBuilder builder)
    {
        if (!builder.ShouldSerialize("Minimum Pool Size")) builder.MinPoolSize = 1;
        if (!builder.ShouldSerialize("Maximum Pool Size")) builder.MaxPoolSize = 5;
        return builder;
    }

    private static SslMode ParseSslMode(string value) => value.ToLowerInvariant() switch
    {
        "disable" => SslMode.Disable,
        "allow" => SslMode.Allow,
        "prefer" => SslMode.Prefer,
        "require" => SslMode.Require,
        "verify-ca" => SslMode.VerifyCA,
        "verify-full" => SslMode.VerifyFull,
        _ => throw new ArgumentException("DATABASE_URL sslmode is not supported"),
    };

    private static string ParseTargetSession(string value) => value.ToLowerInvariant() switch
    {
        "any" => "any",
        "read-write" => "read-write",
        "read-only" => "read-only",
        "primary" => "primary",
        "standby" => "standby",
        "prefer-primary" => "prefer-primary",
        "prefer-standby" => "prefer-standby",
        _ => throw new ArgumentException("DATABASE_URL target_session_attrs is not supported"),
    };
}
