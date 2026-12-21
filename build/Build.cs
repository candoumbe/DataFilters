using System;
using System.Collections.Generic;
using System.Linq;
using Candoumbe.Pipelines.Components;
using Candoumbe.Pipelines.Components.Formatting;
using Candoumbe.Pipelines.Components.GitHub;
using Candoumbe.Pipelines.Components.NuGet;
using Candoumbe.Pipelines.Components.Workflows;
using Candoumbe.Pipelines.Tools;
using Fallout.Common;
using Fallout.Common.CI.GitHubActions;
using Fallout.Common.IO;
using Fallout.Common.ProjectModel;
using Fallout.Common.Tooling;
using Fallout.Common.Tools.DotNet;
using Fallout.Common.Tools.GitHub;
using Fallout.Solutions;
using static Serilog.Log;

namespace DataFilters.ContinuousIntegration;


[GitHubActions(
    "integration",
    GitHubActionsImage.Ubuntu2204,
    AutoGenerate = false,
    FetchDepth = 0,
    OnPushBranchesIgnore = [IHaveMainBranch.MainBranchName],
    EnableGitHubToken = true,
    PublishArtifacts = true,
    InvokedTargets = [nameof(IUnitTest.UnitTests), nameof(IPushNugetPackages.Publish), nameof(IPack.Pack)],
    CacheKeyFiles = ["global.json", "src/**/*.csproj"],
    ImportSecrets =
    [
        nameof(IPushNugetPackages.NuGetApiKey),
        nameof(IReportCoverage.CodecovToken),
    ],
    OnPullRequestExcludePaths =
    [
        "docs/*",
        "README.md",
        "CHANGELOG.md",
        "LICENSE"
    ]
)]
[GitHubActions(
    "delivery",
    GitHubActionsImage.Ubuntu2204,
    AutoGenerate = false,
    FetchDepth = 0,
    OnPushBranches = [IHaveMainBranch.MainBranchName, IGitFlow.ReleaseBranch + "/*"],
    InvokedTargets =
    [
        nameof(IUnitTest.UnitTests),
        nameof(IPushNugetPackages.Publish),
        nameof(ICreateGithubRelease.AddGithubRelease)
    ],
    EnableGitHubToken = true,
    CacheKeyFiles = ["global.json", "src/**/*.csproj"],
    PublishArtifacts = true,
    ImportSecrets =
    [
        nameof(IPushNugetPackages.NuGetApiKey),
        nameof(IReportCoverage.CodecovToken)
    ],
    OnPullRequestExcludePaths =
    [
        "docs/*",
        "README.md",
        "CHANGELOG.md",
        "LICENSE"
    ]
)]

[GitHubActions("nightly", GitHubActionsImage.Ubuntu2204,
    AutoGenerate = false,
    FetchDepth = 0,
    OnCronSchedule = "0 0 * * *",
    InvokedTargets = [nameof(IMutationTest.MutationTests), nameof(IPushNugetPackages.Pack)],
    OnPushBranches = [IHaveDevelopBranch.DevelopBranchName],

    CacheKeyFiles =
    [
        "src/**/*.csproj",
        "test/**/*.csproj",
        "stryker-config.json",
        "test/**/*/xunit.runner.json"
    ],
    EnableGitHubToken = true,
    ImportSecrets =
    [
        nameof(IPushNugetPackages.NuGetApiKey),
        nameof(IReportCoverage.CodecovToken),
        nameof(IMutationTest.StrykerDashboardApiKey)
    ],
    PublishArtifacts = true
)]
[GitHubActions("nightly-manual", GitHubActionsImage.Ubuntu2204,
    AutoGenerate = false,
    FetchDepth = 0,
    On = [GitHubActionsTrigger.WorkflowDispatch],
    InvokedTargets = [nameof(IUnitTest.Compile), nameof(IPushNugetPackages.Pack)],
    CacheKeyFiles =
    [
        "src/**/*.csproj",
        "test/**/*.csproj",
        "test/**/*/stryker-config.json",
        "test/**/*/xunit.runner.json"
    ],
    EnableGitHubToken = true,
    ImportSecrets =
    [
        nameof(IPushNugetPackages.NuGetApiKey),
        nameof(IReportCoverage.CodecovToken),
        nameof(IMutationTest.StrykerDashboardApiKey)
    ],
    PublishArtifacts = true
)]
[DotNetVerbosityMapping]
public class Build : EnhancedBuild,
    ICanRegenerateGitHubWorkflows,
    IHaveSolution,
    IHaveSourceDirectory,
    IHaveTestDirectory,
    IGitFlowWithPullRequest,
    IClean,
    IRestore,
    IDotnetFormat,
    IUnitTest,
    IMutationTest,
    IBenchmark,
    IReportUnitTestCoverage,
    IPushNugetPackages,
    ICreateGithubRelease
{

    [Fallout.Common.ProjectModel.Solution]
    [Required]
    public readonly Fallout.Common.ProjectModel.Solution Solution;

    ///<inheritdoc/>
    Fallout.Common.ProjectModel.Solution IHaveSolution.Solution => Solution;

    public static int Main() => Execute<Build>(x => ((ICompile)x).Compile);

    ///<inheritdoc/>
    IEnumerable<AbsolutePath> IClean.DirectoriesToDelete =>
        [
            .. this.Get<IHaveSourceDirectory>().SourceDirectory.GlobDirectories("**/bin", "**/obj"),
            .. this.Get<IHaveTestDirectory>().TestDirectory.GlobDirectories("**/bin", "**/obj")
        ];

    /// <inheritdoc />
    Configure<DotNetToolRestoreSettings> IRestore.RestoreToolSettings => settings => settings.SetDisableParallel(true);

    ///<inheritdoc/>
    IEnumerable<Project> IUnitTest.UnitTestsProjects => this.Get<IHaveSolution>().Solution.GetAllProjects("*UnitTests");

    ///<inheritdoc/>
    IEnumerable<Project> IBenchmark.BenchmarkProjects => this.Get<IHaveSolution>().Solution.GetAllProjects("*.PerformanceTests");

    ///<inheritdoc/>
    bool IReportCoverage.ReportToCodeCov => this.Get<IReportCoverage>().CodecovToken is not null;

    ///<inheritdoc/>
    IEnumerable<AbsolutePath> IPack.PackableProjects => this.Get<IHaveSourceDirectory>().SourceDirectory.GlobFiles("**/*.csproj");

    ///<inheritdoc/>
    IEnumerable<PushNugetPackageConfiguration> IPushNugetPackages.PublishConfigurations =>
    [
        new NugetPushConfiguration(apiKey: this.As<IPushNugetPackages>()?.NuGetApiKey,
            source: new Uri("https://api.nuget.org/v3/index.json"),
            canBeUsed: () => this.As<IPushNugetPackages>()?.NuGetApiKey is not null),
        new GitHubPushNugetConfiguration(githubToken: this.Get<IHaveGitHubRepository>().GitHubToken,
            source: new Uri($"https://nuget.pkg.github.com/{this.Get<IHaveGitHubRepository>().GitRepository.GetGitHubOwner()}/index.json"),
            canBeUsed: () => this.As<ICreateGithubRelease>()?.GitHubToken is not null)
    ];

    /// <inheritdoc />
    bool IDotnetFormat.VerifyNoChanges => IsServerBuild;

    /// <summary>
    /// Projects to be targeted by mutation tests.
    /// </summary>
    private static readonly string[] s_projects = ["DataFilters", "DataFilters.Expressions", "DataFilters.Queries"];

    /// <inheritdoc />
    IEnumerable<MutationProjectConfiguration> IMutationTest.MutationTestsProjects =>
    [
        ..s_projects.Select(projectName => new MutationProjectConfiguration(sourceProject: Solution.AllProjects.Single(csproj => csproj.Name == projectName),
                                                                            testProjects: Solution.AllProjects.Where(csproj => string.Equals(csproj.Name, $"{projectName}.UnitTests")),
                                                                            configurationFile: this.Get<IHaveTestDirectory>().TestDirectory / $"{projectName}.UnitTests" / "stryker-config.json"))
    ];

    /// <summary>
    /// Gets the Stryker settings for mutation testing.
    /// </summary>
    Configure<StrykerSettings> IMutationTest.StrykerArgumentsSettings => settings =>
    {
        if (EnvironmentInfo.HasVariable("IS_DEVCONTAINER"))
        {
            Information("Running in a dev container, adjusting Stryker settings accordingly.");
            settings = settings.ResetOpenReport();
        }

        return settings;
    };

}