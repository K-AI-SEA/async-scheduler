using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AsyncScheduler.Tests;

[Collection("scheduler")]   // sets process-wide environment variables
public sealed class MountedConfigFileTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("async-scheduler-config").FullName;

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(MountedConfigFile.PathVariable, null);
        Environment.SetEnvironmentVariable("Scheduler__AsyncWorkerCount", null);
        Directory.Delete(dir, recursive: true);
    }

    private string Write(string json, string name = "appsettings.json")
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, json);
        return path;
    }

    private static int WorkerCount(IConfiguration c) => c.GetValue<int>("Scheduler:WorkerCount");

    [Fact]
    public void The_service_reads_CONFIG_FILE_and_env_vars_win_over_it()
    {
        Environment.SetEnvironmentVariable(MountedConfigFile.PathVariable,
            Write("""{ "Scheduler": { "WorkerCount": 3, "AsyncWorkerCount": 4 } }"""));
        Environment.SetEnvironmentVariable("Scheduler__AsyncWorkerCount", "7");

        using var factory = new WebApplicationFactory<Program>();
        var options = factory.Services.GetRequiredService<IOptions<SchedulerOptions>>().Value;

        Assert.Equal(3, options.WorkerCount);
        Assert.Equal(7, options.AsyncWorkerCount);
    }

    [Fact]
    public void A_missing_CONFIG_FILE_fails_startup()
    {
        Environment.SetEnvironmentVariable(MountedConfigFile.PathVariable, Path.Combine(dir, "nope.json"));
        using var factory = new WebApplicationFactory<Program>();
        var ex = Assert.Throws<FileNotFoundException>(() => factory.CreateClient());
        Assert.Contains("CONFIG_FILE", ex.Message);
    }

    [Fact]
    public void The_default_file_is_used_when_present_and_optional_when_not()
    {
        using var configuration = new ConfigurationManager();
        var path = Path.Combine(dir, "appsettings.json");
        configuration.AddMountedConfigFile("/nowhere", null, path);
        Assert.Equal(0, WorkerCount(configuration));

        Write("""{ "Scheduler": { "WorkerCount": 3 } }""");
        configuration.AddMountedConfigFile("/nowhere", null, path);
        Assert.Equal(3, WorkerCount(configuration));
    }

    [Fact]
    public void A_dot_file_can_be_named()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddMountedConfigFile("/nowhere", Write("""{ "Scheduler": { "WorkerCount": 3 } }""", ".scheduler.json"));
        Assert.Equal(3, WorkerCount(configuration));
    }

    [Theory]
    [InlineData("content-root")]
    [InlineData("default")]
    [InlineData("required")]
    public void A_directory_where_the_file_should_be_fails_startup(string where)
    {
        var path = Path.Combine(dir, "appsettings.json");
        Directory.CreateDirectory(path);
        using var configuration = new ConfigurationManager();
        var ex = Assert.Throws<InvalidOperationException>(() => configuration.AddMountedConfigFile(
            where == "content-root" ? dir : "/nowhere",
            where == "required" ? path : null,
            where == "default" ? path : "/nowhere/appsettings.json"));
        Assert.Contains("is a directory", ex.Message);
    }
}
