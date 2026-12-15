namespace Dashboard.Metrics;

public static class DoraDeployments
{
    public sealed record Sample(Deployment Deployment, bool CausedFailure, double? RecoveryHours);

    public static IEnumerable<Sample> Measure(IEnumerable<Deployment> deployments)
    {
        foreach (var group in deployments.Where(d => d.Succeeded || d.PostDeploymentRejected)
                     .GroupBy(d => (d.RepositoryId?.ToUpperInvariant(), d.PipelineId, d.EnvironmentId)))
        {
            var canCorrelate = group.Key.Item1 is not null && group.Key.PipelineId is not null && group.Key.EnvironmentId is not null;
            Deployment? nextSuccess = null;
            foreach (var deploy in group.OrderByDescending(d => d.Finished).ThenBy(d => d.Succeeded))
            {
                var laterSuccess = canCorrelate && nextSuccess is not null && nextSuccess.Finished > deploy.Finished
                    ? nextSuccess : null;
                yield return new(deploy, deploy.PostDeploymentRejected, deploy.PostDeploymentRejected && laterSuccess is not null
                    ? (laterSuccess.Finished - deploy.Finished).TotalHours : null);
                if (deploy.Succeeded)
                    nextSuccess = deploy;
            }
        }
    }

    public static string FrequencyLevel(double? perDay) => perDay switch
    {
        null => "Sem dados", >= 1 => "Elite", >= 1d / 7 => "Alta", >= 1d / 30 => "Média", _ => "Baixa"
    };

    public static string LeadTimeLevel(double? hours) => DurationLevel(hours, 24, 168, 720);
    public static string RecoveryLevel(double? hours) => DurationLevel(hours, 1, 24, 168);

    public static string FailureLevel(double? percent) => percent switch
    {
        null => "Sem dados", <= 5 => "Elite", <= 10 => "Alta", <= 15 => "Média", _ => "Baixa"
    };

    private static string DurationLevel(double? value, double elite, double high, double medium) => value switch
    {
        null => "Sem dados", var n when n < elite => "Elite", var n when n < high => "Alta",
        var n when n < medium => "Média", _ => "Baixa"
    };
}
