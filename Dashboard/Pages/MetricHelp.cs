namespace Dashboard.Pages;

internal sealed record MetricHelp(string Label, string Description)
{
    internal static MetricHelp Get(string key) => key switch
    {
        "layer" => new("Camada", "Nos PRs, arquivos em pastas configuradas (por padrão, Angular) são Frontend; os demais, Backend. Um PR pode aparecer nas duas camadas. Builds e deploys usam o nome da definição ou, para deploys, também o do ambiente (angular, front ou web), respeitando os repositórios sem Frontend. Pushes ficam em Backend."),
        "opened" => new("PRs abertos", "Conta os PRs criados no período, mesmo que já tenham sido completados. Exclui PRs abandonados."),
        "completed" => new("PRs completados", "Conta os PRs completados no período, mesmo que tenham sido criados antes dele."),
        "openTime" => new("Tempo médio em aberto", "Média das horas entre a criação e o fechamento dos PRs completados no período."),
        "lines" => new("Linhas alteradas por PR", "Para PRs criados no período, divide as linhas adicionadas e removidas na última iteração pelo número de PRs com diff mensurável. Uma linha substituída conta como duas."),
        "build" => new("Duração média de build", "Média dos minutos entre o início e o fim dos builds encerrados no período. Não inclui tempo em fila."),
        "pushes" => new("Pushes", "Conta operações de Git push no período, não commits nem linhas alteradas."),
        "deploy" => new("Deploys em PRD", "Conta tentativas bem-sucedidas de releases clássicos em ambientes de produção configurados. Se houver aprovações manuais pós-deploy, é preciso que todas sejam aceitas. Deploys YAML não entram."),
        "frequency" => new("Frequência de deploy", "Divide os deploys clássicos bem-sucedidos em PRD pelo número de dias corridos da janela, incluindo o primeiro e o último dia."),
        "lead" => new("Lead time de mudanças", "Mediana (e média) das horas entre o merge de um PR em main/master no período e o primeiro deploy bem-sucedido do mesmo repositório e camada que comprovadamente incluiu seu commit. Sem vínculo comprovado, o PR fica fora."),
        "cfr" => new("Taxa de falha de mudanças", "Divide as tentativas de deploy em PRD com aprovação manual pós-deploy rejeitada pela soma de tentativas bem-sucedidas e rejeitadas no pós-deploy. Cancelamentos e erros de execução sem essa rejeição ficam fora."),
        "mttr" => new("Tempo de recuperação (MTTR)", "Média das horas entre a rejeição manual pós-deploy em PRD e o próximo deploy bem-sucedido do mesmo repositório, pipeline e ambiente. Sem recuperação observada, a rejeição não entra na média."),
        "trend" => new("Tendência no período", "Mostra a métrica selecionada por dia, semana ou mês, conforme o filtro. Os grupos usam datas UTC; as semanas começam na segunda-feira."),
        "ranking" => new("Repositórios mais alterados", "Mostra até oito repositórios com mais operações de Git push no período, não os que tiveram mais commits ou linhas alteradas."),
        "delivery" => new("Deploys em produção e PRs completados", "Compara, em cada grupo do período, os deploys clássicos bem-sucedidos em PRD com os PRs completados. A comparação não indica que os PRs do grupo foram publicados naqueles deploys."),
        "deployList" => new("Deploys recentes em produção", "Lista as tentativas mais recentes no recorte, incluindo falhas de execução e rejeições manuais pós-deploy. Não inclui cancelamentos, abandonos ou rejeições pré-deploy."),
        "approvers" => new("Aprovadores de pull requests", "Para cada pessoa, conta os PRs completados no período em que registrou um voto de aprovação ou aprovação com sugestões. Não conta o autor nem grupos de revisores."),
        "stale" => new("PRs abertos há mais tempo", "PRs ainda ativos, criados no período, cuja idade desde a criação ultrapassa o limite configurado. A lista começa pelos mais antigos."),
        "goals" => new("Metas de PR", "Percentual de PRs completados que atingiram a meta entre os que puderam ser medidos. O gráfico também mostra os PRs sem medição, que não entram no percentual."),
        "size" => new("PR Size", "Soma de linhas adicionadas e removidas na última iteração de cada PR completado. Uma substituição vale duas linhas; diffs indisponíveis não entram no percentual."),
        "review" => new("PR Review Time", "Tempo da primeira interação de outra pessoa até o último voto de aprovação antes do merge. Se não houve interação anterior ao último voto, conta a partir da criação. Sem aprovação registrada, fica sem medição."),
        "lifecycle" => new("PR Lifecycle", "Tempo da criação até o fechamento de cada PR completado no período."),
        "pickup" => new("PR Pickup Time", "Tempo da criação até o primeiro comentário de texto ou voto diferente de zero de outra pessoa, antes ou no momento do merge. A média usa apenas PRs completados com essa medição."),
        "pendingApprovals" => new("Aprovações pós-deploy pendentes", "Conta etapas de releases clássicos em PRD com aprovação manual pós-deploy ainda pendente. A espera começa na criação da aprovação pendente mais antiga da etapa. Não entra na taxa de falha enquanto estiver pendente."),
        "pending" => new("Commits pendentes", "Commits da branch main ou master que não estão no commit do artefato do último deploy clássico bem-sucedido em PRD. Sem deploy registrado, conta o histórico da branch."),
        "waiting" => new("Dias sem publicar em PRD", "Dias corridos em UTC desde o início da espera; o cartão mostra a maior espera entre os repositórios."),
        "pendingCommit" => new("Início da espera", "Data do primeiro commit pendente posterior ao último deploy bem-sucedido. Na falta dela, usa o primeiro merge posterior confirmado como pendente. Sem deploy registrado, usa o commit mais antigo da branch."),
        "lastDeploy" => new("Último deploy em PRD", "Data do último deploy clássico bem-sucedido em produção associado ao repositório. É uma referência, não o início da contagem de dias de espera."),
        "flagCriteria" => new("Critério de inclusão", "Procura Flag no título, nas tags e no texto visível da descrição do tipo de demanda configurado. Aceita formas como Flags, FeatureFlag, flag-x e FF, sem distinguir maiúsculas ou acentos."),
        "activeFlags" => new("Flags ativas", "Conta as demandas de Feature Flag no recorte que não estão em Closed, Removed ou outro estado final configurado. Não indica ativação no código."),
        "flagAge" => new("Idade da flag", "Dias completos desde a criação da demanda; se a data não estiver disponível, a idade não é exibida."),
        "averageFlagAge" => new("Idade média das flags", "Média em dias desde a criação das demandas de Feature Flag abertas com data de criação válida no recorte."),
        "oldestFlag" => new("Flag ativa mais antiga", "Demanda de Feature Flag aberta com a data de criação válida mais antiga no recorte. A idade é exibida em dias completos."),
        "flagQueue" => new("Fila de remoção", "Conta demandas de Feature Flag abertas cujo item pai está em estado fechado configurado há mais tempo que o limite definido. A lista começa pelos pais fechados há mais tempo."),
        "flagTrend" => new("Evolução da dívida", "Por semana, conta as criações e os encerramentos conhecidos das demandas no recorte. O saldo acumula criações menos encerramentos, inclusive o saldo anterior às 12 semanas exibidas. Não reconstitui reaberturas."),
        "unparentedFlags" => new("Demandas abertas sem item pai", "Lista demandas de Feature Flag abertas no recorte sem ID de pai nem vínculo hierárquico com um item pai."),
        "technologyBranching" => new("Modelo de branches", "Estimativa que combina refs atuais e destinos de PRs completados na janela. Trunk-based exige predominância de merges na branch principal e uma mediana curta entre criação e fechamento do PR. GitFlow exige develop/development e predominância de integrações em develop/development ou release/*. Sinais insuficientes ficam como Indefinido."),
        "technologyDotNet" => new("Alvos .NET", "Lê os TFMs literais de projetos e Directory.Build.props na branch padrão. A tabela distingue alvos, SDK declarado em global.json e imagens base .NET em Dockerfiles. Isso não mede o SDK instalado nos servidores."),
        "technologyAngular" => new("Versões Angular", "Lê a faixa de @angular/core no package.json da raiz e das pastas Frontend configuradas. Quando encontra uma versão resolvida no package-lock.json correspondente, mostra também essa versão."),
        "technologySupport" => new("Fora de suporte", "Conta repositórios com pelo menos uma versão detectada cuja data de fim de suporte passou. .NET Framework e .NET Standard são separados; versões sem data conhecida não são classificadas como fora de suporte."),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null)
    };
}
