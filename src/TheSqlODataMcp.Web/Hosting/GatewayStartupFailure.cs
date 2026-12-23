using Microsoft.Extensions.Options;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Turns an invalid configuration into an operator-facing message and a conventional exit code instead of an
/// unhandled-exception stack trace (Q3-13). Only configuration exceptions are handled: every other failure keeps
/// its normal crash behaviour so a real defect is never reported as a settings problem.
/// </summary>
public static class GatewayStartupFailure
{
    /// <summary>Exit code for a configuration error (sysexits <c>EX_CONFIG</c>).</summary>
    public const int ConfigurationExitCode = 78;

    public static bool TryGetErrors(Exception exception, out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(exception);

        switch (exception)
        {
            case GatewayConfigurationException configuration:
                errors = configuration.Errors;
                return true;
            case OptionsValidationException validation:
                errors = [.. validation.Failures];
                return true;
            case InvalidDataException file when file.Message.StartsWith("Failed to load configuration from file", StringComparison.Ordinal):
                // A configuration file that is not valid JSON: the outer message names the file; the inner parser message is not shown.
                errors = [file.Message];
                return true;
            default:
                errors = [];
                return false;
        }
    }

    public static int Report(IReadOnlyList<string> errors, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine("thesqlodatamcp cannot start: the configuration is invalid.");
        foreach (var error in errors)
        {
            writer.WriteLine(" - " + error);
        }

        writer.WriteLine("Fix the settings above (appsettings files, environment variables or command line) and start again.");
        writer.WriteLine("Secret values are never printed. Guide: docs/guides/troubleshooting.md");
        return ConfigurationExitCode;
    }
}
