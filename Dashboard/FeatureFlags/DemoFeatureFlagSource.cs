namespace Dashboard.FeatureFlags;

public sealed class DemoFeatureFlagSource(TimeProvider clock) : IFeatureFlagSource
{
    public Task<FlagReviewItems> LoadReviewItemsAsync(string workItemType, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        IReadOnlyList<FlagWorkItem> demands =
        [
            new(412, workItemType, "Checkout unificado para pedidos nacionais", "Closed", 305, null, null, null, "Ana Ribeiro"),
            new(428, workItemType, "Habilitar pagamentos via Pix", "Closed", 305, null, null, null),
            new(516, workItemType, "Ativar novo painel de operações", "Active", 466, null, null, null, "Bruno Costa", Tags: "featureFlags"),
            new(552, workItemType, "Exibir o rastreio de pedidos na conta", "Closed", 501, null, null, null),
            new(590, workItemType, "Migrar notificações de estoque", "Active", 570, null, null, null),
            new(614, workItemType, "Habilitar alertas de atraso na entrega", "Active", null, null, null, null, "Camila Alves", Tags: "featureFlags"),
            new(621, workItemType, "Testar Feature Flags no fluxo de cupons", "New", null, null, null, null)
        ];
        IReadOnlyList<FlagWorkItem> parents =
        [
            new(305, "Feature", "Modernização do checkout", "Closed", null, now.AddDays(-32), null, null),
            new(466, "Feature", "Visibilidade para operações", "Closed", null, null, now.AddDays(-24), null),
            new(501, "Feature", "Experiência pós-compra", "Closed", null, now.AddDays(-18), null, null),
            new(570, "Feature", "Notificações de inventário", "Closed", null, now.AddDays(-6), null, null)
        ];
        return Task.FromResult(new FlagReviewItems(demands, parents));
    }
}
