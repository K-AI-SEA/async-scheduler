using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;

namespace AsyncScheduler;

/// <summary>
/// Settings mounted into the container: <c>/config/appsettings.json</c> when present, or the file named by
/// <c>CONFIG_FILE</c>, which must exist. Environment variables still win over the file.
/// Fails startup where a mount clearly went wrong: running on with an empty <c>Jobs</c> config would make the
/// reconcile in <see cref="ConfiguredJobs"/> remove every config job from a durable store.
/// </summary>
public static class MountedConfigFile
{
    public const string PathVariable = "CONFIG_FILE";
    public const string DefaultPath = "/config/appsettings.json";

    public static void AddMountedConfigFile(this ConfigurationManager configuration, string contentRoot,
        string? requiredPath, string defaultPath = DefaultPath)
    {
        // Docker creates a directory at the target when the host side of a file mount does not exist.
        RefuseDirectory(Path.Combine(contentRoot, "appsettings.json"));

        var required = !string.IsNullOrWhiteSpace(requiredPath);
        var path = Path.GetFullPath(required ? requiredPath! : defaultPath);
        RefuseDirectory(path);
        if (!File.Exists(path))
        {
            if (required) throw new FileNotFoundException($"{PathVariable} points at a missing file: {path}", path);
            return;
        }

        var source = new JsonConfigurationSource
        {
            // No exclusions: the default provider hides dot-files, which would report an existing file as missing.
            FileProvider = new PhysicalFileProvider(Path.GetDirectoryName(path)!, ExclusionFilters.None),
            Path = Path.GetFileName(path),
            Optional = false,
            ReloadOnChange = false,   // settings and Jobs are only applied at startup
        };
        // Just before the plain environment variables, so they (and the command line) override the file.
        var sources = ((IConfigurationBuilder)configuration).Sources;
        var env = sources.ToList().FindLastIndex(s => s is EnvironmentVariablesConfigurationSource { Prefix: null or "" });
        sources.Insert(env < 0 ? sources.Count : env, source);
    }

    private static void RefuseDirectory(string path)
    {
        if (Directory.Exists(path))
            throw new InvalidOperationException(
                $"Config file {path} is a directory. Docker creates one when the host file of a mount does not exist: check the mount's source path.");
    }
}
