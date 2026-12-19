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
            new(516, workItemType, "Ativar novo painel de operações", "Active", null, null, null, null, "Bruno Costa", Tags: "featureFlags", CreatedAt: now.AddDays(-94), RelatedIds: [466, 501]),
            new(552, workItemType, "Exibir o rastreio de pedidos na conta", "Closed", 501, null, null, null),
            new(590, workItemType, "Migrar notificações de estoque", "Active", 570, null, null, null),
            new(614, workItemType, "Habilitar alertas de atraso na entrega", "Active", null, null, null, null, "Camila Alves", CreatedAt: now.AddDays(-41), Description: "<p>Controlar a ativação com uma <strong>Flag</strong>.</p>"),
            new(621, workItemType, "Testar Feature Flags no fluxo de cupons", "New", null, null, null, null, CreatedAt: now.AddDays(-9)),
            new(630, workItemType, "Novo seletor de frete", "Active", 305, null, null, null, "Ana Ribeiro", Tags: "featureFlags", CreatedAt: now.AddDays(-55)),
            new(633, workItemType, "Feature Flag de autenticação", "Closed", null, now.AddDays(-35), null, null, CreatedAt: now.AddDays(-65)),
            new(635, workItemType, "Retirar busca antiga", "Removed", null, now.AddDays(-26), now.AddDays(-14), null, Tags: "featureFlags", CreatedAt: now.AddDays(-72)),
            new(640, workItemType, "Feature Flag de entrega expressa", "Closed", null, now.AddDays(-5), null, null, CreatedAt: now.AddDays(-21)),
            new(644, workItemType, "Novo cálculo de prazo", "Active", 570, null, null, null, "Bruno Costa", Tags: "featureFlags", CreatedAt: now.AddDays(-3))
        ];
        IReadOnlyList<FlagWorkItem> linkedItems =
        [
            new(305, "Feature", "Modernização do checkout", "Closed", null, now.AddDays(-32), null, null),
            new(466, "Feature", "Visibilidade para operações", "Closed", null, null, now.AddDays(-24), null),
            new(501, "Feature", "Experiência pós-compra", "Closed", null, now.AddDays(-18), null, null),
            new(570, "Feature", "Notificações de inventário", "Closed", null, now.AddDays(-6), null, null)
        ];
        FlagBoard[] boards =
        [
            new("commerce", "Comércio", [new(@"Demo\Comércio", true)]),
            new("platform", "Plataforma", [new(@"Demo\Plataforma", false)]),
            new("operations", "Operações", [new(@"Demo\Operações", true)])
        ];
        demands = demands.Select(item => item with
        {
            AreaPath = item.Id switch
            {
                516 or 635 => @"Demo\Operações",
                614 or 640 => @"Demo\Plataforma",
                _ => @"Demo\Comércio\Checkout"
            }
        }).ToArray();
        return Task.FromResult(new FlagReviewItems(demands, linkedItems, boards));
    }
}
