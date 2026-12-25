// Compiled into the two acceptance labs only. No hosted modes in the release payload.
internal static class HostedWindows
{
    internal static bool IsArcaRunner =>
        OperatingSystem.IsWindows() && Environment.Is64BitProcess &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") == "MomentumWS/Arca" &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GITHUB_RUN_ID"));
}
