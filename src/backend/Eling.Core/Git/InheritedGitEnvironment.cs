using CliWrap.Builders;

namespace Eling.Core.Git;

/// <summary>
/// Keeps a child git process on the repository it is started in. A git hook
/// exports variables that select the repository being committed to, and every
/// process started from that hook inherits them, so an unprotected git command
/// would write to that repository or its index instead.
/// </summary>
public static class InheritedGitEnvironment
{
    // The list of `git rev-parse --local-env-vars`, plus the identity a hook
    // exports. Settings that do not select a repository, such as
    // GIT_SSH_COMMAND, stay: reaching the remote can depend on them.
    private static readonly string[] VariableNames =
    [
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_CONFIG",
        "GIT_CONFIG_PARAMETERS",
        "GIT_CONFIG_COUNT",
        "GIT_OBJECT_DIRECTORY",
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_IMPLICIT_WORK_TREE",
        "GIT_GRAFT_FILE",
        "GIT_INDEX_FILE",
        "GIT_NO_REPLACE_OBJECTS",
        "GIT_REPLACE_REF_BASE",
        "GIT_PREFIX",
        "GIT_SHALLOW_FILE",
        "GIT_COMMON_DIR",
        "GIT_AUTHOR_NAME",
        "GIT_AUTHOR_EMAIL",
        "GIT_AUTHOR_DATE",
        "GIT_COMMITTER_NAME",
        "GIT_COMMITTER_EMAIL",
        "GIT_COMMITTER_DATE",
    ];

    public static EnvironmentVariablesBuilder ClearInheritedGitRepository(this EnvironmentVariablesBuilder environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        foreach (var name in VariableNames)
        {
            environment.Set(name, null);
        }

        return environment;
    }
}
