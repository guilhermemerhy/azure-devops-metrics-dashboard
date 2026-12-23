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

    internal const int HighFrequencyDays = 7, MediumFrequencyDays = 30;
    internal const int EliteLeadHours = 24, HighLeadHours = 7 * 24, MediumLeadHours = 30 * 24;
    internal const int EliteFailurePercent = 5, HighFailurePercent = 10, MediumFailurePercent = 15;
    internal const int EliteRecoveryHours = 1, HighRecoveryHours = 24, MediumRecoveryHours = 7 * 24;

    public static string FrequencyLevel(double? perDay) => perDay switch
    {
        null => "Sem dados", >= 1 => "Elite", >= 1d / HighFrequencyDays => "Alta", >= 1d / MediumFrequencyDays => "Média", _ => "Baixa"
    };

    public static string LeadTimeLevel(double? hours) => DurationLevel(hours, EliteLeadHours, HighLeadHours, MediumLeadHours);
    public static string RecoveryLevel(double? hours) => DurationLevel(hours, EliteRecoveryHours, HighRecoveryHours, MediumRecoveryHours);

    public static string FailureLevel(double? percent) => percent switch
    {
        null => "Sem dados", <= EliteFailurePercent => "Elite", <= HighFailurePercent => "Alta",
        <= MediumFailurePercent => "Média", _ => "Baixa"
    };

    private static string DurationLevel(double? value, double elite, double high, double medium) => value switch
    {
        null => "Sem dados", var n when n < elite => "Elite", var n when n < high => "Alta",
        var n when n < medium => "Média", _ => "Baixa"
    };
}
