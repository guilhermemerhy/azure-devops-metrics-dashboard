# Métricas de engenharia · Azure DevOps

Dashboard em ASP.NET Core 10 (Razor Pages) para acompanhar pull requests, atividade Git, builds, deploys em produção e revisar candidatas à remoção de feature flags. A interface é em português. Filtre por datas e digite o nome para selecionar um ou mais repositórios; sem seleção, todos são incluídos. Agrupe a tendência por dia, semana ou mês.

## Executar em demonstração

Instale o [SDK do .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0). Na raiz do projeto:

```sh
dotnet run --project Dashboard --urls http://localhost:5000
```

Acesse [localhost:5000](http://localhost:5000). O modo demonstração vem habilitado e usa dados fictícios, sem credenciais. Os gráficos usam Chart.js via CDN; se a CDN estiver inacessível, os cartões e a tabela continuam disponíveis.

## Executar com Docker no Linux

Com o Docker instalado, execute na raiz do projeto (não é necessário instalar o SDK do .NET no host):

```sh
docker build -t azure-devops-metrics-dashboard .
docker run --rm -p 127.0.0.1:8080:8080 azure-devops-metrics-dashboard
```

Abra [localhost:8080](http://localhost:8080) para o dashboard e [localhost:8080/feature-flags](http://localhost:8080/feature-flags) para a fila de revisão. O contêiner executa sem root e escuta na porta 8080. O exemplo publica a porta apenas na interface local.

Para usar dados reais, exporte `AZURE_DEVOPS_PAT` no terminal conforme a próxima seção e passe o nome da variável ao contêiner, sem incluir o valor na imagem nem no comando:

```sh
docker run --rm -p 127.0.0.1:8080:8080 \
  --env AZURE_DEVOPS_PAT \
  --env AzureDevOps__DemoMode=false \
  --env AzureDevOps__Organization=minha-organizacao \
  --env 'AzureDevOps__Project=Meu Projeto' \
  azure-devops-metrics-dashboard
```

Se os nomes dos ambientes de produção forem diferentes de `PRD` e `Production`, passe também `AzureDevOps__ProductionEnvironments__0` e `AzureDevOps__ProductionEnvironments__1` como variáveis de ambiente.

## Conectar ao Azure DevOps Services

A configuração fica na seção `AzureDevOps` do arquivo `Dashboard/appsettings.json` e pode ser sobrescrita por variáveis de ambiente. Use o nome da organização (o segmento depois de `dev.azure.com/`) e o nome ou ID do projeto. Escolha os nomes exatos (sem distinção de maiúsculas) dos ambientes de produção em **Pipelines → Environments**.

Exemplo em Bash, fornecendo o PAT sem gravá-lo no histórico:

```sh
export AzureDevOps__DemoMode=false
export AzureDevOps__Organization='minha-organizacao'
export AzureDevOps__Project='Meu Projeto'
export AzureDevOps__ProductionEnvironments__0='PRD'
export AzureDevOps__ProductionEnvironments__1='Production'
read -rsp 'PAT do Azure DevOps: ' AZURE_DEVOPS_PAT; echo
export AZURE_DEVOPS_PAT

dotnet run --project Dashboard --urls http://localhost:5000
```

Para usar apenas um nome via variáveis, defina o segundo valor como vazio. Para mais nomes, adicione novos índices à lista. O PAT é lido exclusivamente da variável de ambiente `AZURE_DEVOPS_PAT` do processo: não o inclua no appsettings, código, GitHub ou navegador. Crie um PAT com validade limitada para a organização, com os escopos:

- **Code (Read)** — `vso.code` (repositórios, PRs e pushes).
- **Build (Read)** — `vso.build` (execuções de build).
- **Work Items (Read)** — `vso.work` (Demand e seus itens pai para a aba Feature Flags).
- **Release (Read)** — `vso.release` (histórico de deploy e artefatos dos releases clássicos). Não é necessário dar acesso aos ambientes YAML.

A conta do PAT também precisa ter acesso ao projeto, aos repositórios, aos pipelines e aos ambientes consultados. O app não tem login próprio: não o exponha em rede sem autenticação e controle de acesso à frente dele.

O dashboard ignora repositórios que o Azure DevOps marca como desabilitados (`isDisabled`) ou em manutenção (`isInMaintenance`). O cache em memória de repositórios e dos dados de uma consulta dura 5 minutos por padrão (`AzureDevOps__CacheMinutes`; use `0` para desativar). A chave dos dados inclui a organização, o projeto, as datas e os repositórios selecionados; trocar apenas o agrupamento não refaz a busca. `AzureDevOps__MaxConcurrency` limita as chamadas HTTP simultâneas (padrão: 4).

## Separar Frontend e Backend

Use **Projeto** para escolher um agrupamento lógico de repositórios (não muda o projeto conectado do Azure DevOps). Em **Camada**, **Todas** compara os indicadores, o DORA e as tendências sem somar as camadas. A tabela agrupa os repositórios por projeto e mostra subtotais por camada. Selecione uma camada para abrir também as entregas, metas, aprovadores e PRs antigos daquele recorte.

- **Repositórios separados:** nomes como `commerce-web` e `commerce-api` entram no projeto lógico `commerce`. Os prefixos ou sufixos separados por hífen `front`, `frontend`, `web`, `ui` e `app` identificam Frontend; `back`, `backend`, `api`, `service` e `svc` identificam Backend. Sem correspondência, o repositório fica em **Outros**. A configuração explícita por nome do repositório tem prioridade.
- **Monorepo:** configure caminhos em `Paths` (prefixos de diretório, com `/**` opcional; o mais específico vence). Usa os caminhos retornados pela última iteração do PR. Um PR que altera ambas as camadas conta uma vez em cada camada, mas cada camada só contabiliza suas próprias linhas alteradas. O lead time só correlaciona merges e deploys da mesma camada. Builds são identificados pelo nome exato da definição; releases clássicos, pelo nome exato da definição ou, se não houver correspondência, pelo ambiente. As comparações de nomes e caminhos ignoram maiúsculas e minúsculas.

Exemplo de configuração (dentro de `AzureDevOps` em `Dashboard/appsettings.json`):

```json
"RepositoryLayers": {
  "loja-vitrine": { "Project": "commerce", "Layer": "Frontend" },
  "portal": {
    "Project": "portal",
    "Paths": { "/src/frontend/**": "Frontend", "/src/backend/**": "Backend" },
    "Builds": { "Portal Web CI": "Frontend", "Portal API CI": "Backend" },
    "Releases": { "Portal Web CD": "Frontend" },
    "Environments": { "PRD API": "Backend" }
  }
}
```

Ambientes usados para classificar deploy ainda precisam constar em `ProductionEnvironments`. No monorepo, pushes não são separados por caminho; ficam em **Outros**, assim como eventos sem regra correspondente ou PRs sem caminhos disponíveis (por exemplo, acima do limite de 500 arquivos). Deploys sem repositório reconhecido aparecem em **Outros** somente sem filtro de projeto ou repositório. A demo ilustra repositórios separados com `commerce-web` e `commerce-api` e um monorepo com `portal`.

## Como são calculadas as métricas

Pull requests com status `abandoned` ficam fora de todas as métricas, gráficos e listas de PRs.

| Indicador | Regra |
| --- | --- |
| PRs abertos | Pull requests não abandonados criados no período, incluindo os que já foram completados. |
| PRs completados | Pull requests com status `completed` e fechamento no período, mesmo que criados antes. |
| Tempo médio em aberto | Horas entre criação e fechamento dos PRs completados no período. |
| Média de linhas alteradas por PR | Para PRs criados no período, soma de linhas adicionadas e removidas na última iteração comparada com o commit em comum, dividida pelos PRs que puderam ser medidos. Uma linha substituída conta como uma remoção e uma adição. |
| Repositórios mais alterados | O gráfico exibe até oito repositórios com mais operações de Git push no período (não linhas modificadas nem número de commits). |
| Duração média de build | Minutos entre início e término de execuções concluídas no período, sem o tempo em fila, atribuídas ao repositório primário Azure Repos Git do build. |
| Deploys em PRD | Tentativas de deploy de releases clássicos em ambientes configurados que, após a avaliação das aprovações pós-deploy, contam como sucesso no período. Cada tentativa bem-sucedida conta uma vez. Deploys YAML não são incluídos. |
| Lead time de mudanças (DORA) | Mediana e média das horas entre a mesclagem do PR e o fim da primeira entrega bem-sucedida em PRD que incluiu a alteração. O cartão informa o número de PRs medidos. |

O dashboard consulta a API de releases clássicos em `vsrm.dev.azure.com` e compara o nome do ambiente sem diferenciar maiúsculas de minúsculas. Usa o artefato primário (ou o único, se não houver primário) quando é do tipo Build e o associa ao repositório Azure Repos Git da execução indicada. Artefatos não Build, ambíguos ou sem build/repositório identificado só entram no total com **Todos os repositórios**. Se a API omitir a data de conclusão, usa a data da última modificação da tentativa concluída. Sem tentativas concluídas nos ambientes configurados a partir do início do período, a métrica de PRD aparece como indisponível. As médias gerais são ponderadas pelo número de eventos, não pela quantidade de repositórios. As datas são inclusivas, em UTC, e o intervalo é de até 366 dias. A semana começa na segunda-feira.

A média de linhas usa a API de iterações e alterações do PR (`$compareTo=0`) e busca os blobs necessários para calcular o diff por linha. Arquivos binários, ponteiros Git LFS, links simbólicos e submódulos não contam. São considerados textos UTF-8 ou com BOM, ignorando diferenças apenas no terminador de linha. PRs sem diff acessível ou acima dos limites de cálculo (500 arquivos, 1 MiB por blob ou mais de 4.000 edições em um arquivo com mudanças dos dois lados após aparar prefixo e sufixo comuns) ficam fora da média; o dashboard indica a cobertura. PRs medidos com zero linhas alteradas entram na média.

Para o lead time DORA, o intervalo e os agrupamentos seguem a **data de mesclagem**. São considerados apenas PRs concluídos destinados a `refs/heads/main` ou `refs/heads/master`. O deploy também precisa vir de um build de uma dessas branches, no mesmo repositório primário, cujo commit de origem seja o commit de mesclagem (`lastMergeCommit`) ou um descendente comprovado pelo commit comum na API Git. A primeira entrega pode ocorrer depois do fim do intervalo selecionado. PRs sem deploy comprovado não entram na mediana nem na média. Artefatos de outro repositório e alterações replicadas por cherry-pick que não preservam o commit não são correlacionados.

## DORA: frequência, falhas e recuperação

Nos releases clássicos, apenas as **aprovações manuais pós-deploy** afetam o resultado da tentativa. Uma rejeição conta como falha na data da primeira rejeição, mesmo se a API não reportar o deploy como falho. Quando o status do deploy é `succeeded`, a tentativa fica fora das métricas enquanto houver uma aprovação manual sem decisão; com todas aprovadas, conta como sucesso na data da última aprovação, usada para frequência, lead time e recuperação. Aprovações automáticas são ignoradas; sem aprovações manuais, valem o status e o término do deploy. Tentativas com status `partiallySucceeded` ficam fora, mesmo quando há rejeição.

- **Frequência de deploy:** deploys clássicos bem-sucedidos em PRD por dia corrido do intervalo (inclusive em agrupamentos parciais).
- **Taxa de falha de mudanças:** percentual das tentativas classificadas como sucesso ou falha que falharam (por status do deploy ou por rejeição manual) ou cujo próximo sucesso, no mesmo repositório, pipeline e ambiente, foi um hotfix/rollback em até 24 horas. Cancelamentos sem falha nem rejeição não entram. O sinal de remediação usa os prefixos da branch de origem em `AzureDevOps:RemediationBranchPrefixes` e não detecta correções feitas diretamente em `main`.
- **MTTR:** média do tempo entre o término de uma tentativa falha (ou o horário da rejeição manual) e o próximo deploy bem-sucedido do mesmo repositório, pipeline e ambiente. A recuperação pode ocorrer após o período filtrado; falhas sem recuperação observada ficam fora da média.

As faixas do preview são referências heurísticas (Elite/Alta/Média/Baixa), não uma classificação oficial do time. Frequência: ≥1/dia, ≥1/semana, ≥1/mês de 30 dias, abaixo disso. Lead time: <24 h, <7 dias, <30 dias, acima. Falha: ≤5%, ≤10%, ≤15%, acima. MTTR: <1 h, <24 h, <7 dias, acima.

## Metas de PR

Os gráficos usam os PRs mesclados no período e os mesmos filtros do dashboard. Cinza indica meta atingida; laranja, fora da meta. PRs sem medição ficam em uma categoria separada e não entram no denominador do percentual.

- **PR Size:** até 400 linhas alteradas (adições mais remoções, com a mesma regra do diff acima).
- **PR Review Time:** menos de 24 horas. Estimado do primeiro comentário ou voto não neutro de alguém que não seja o autor até o último voto positivo registrado antes do merge. Se o voto positivo for o único evento observável, o início é a criação do PR. Sem voto positivo com data, a duração não é estimada.
- **PR Lifecycle:** menos de 48 horas entre criação e mesclagem.

- **PR Pickup Time:** menos de 12 horas da criação até o primeiro comentário de texto ou voto não neutro de alguém que não seja o autor. Para PRs que saíram de rascunho, o preview usa a criação, pois a consulta de PRs não disponibiliza a data de publicação. PRs sem interação observada não entram na média.

As metas podem ser configuradas em `PullRequestGoals` no appsettings, ou com `PullRequestGoals__SizeLines`, `PullRequestGoals__ReviewHours`, `PullRequestGoals__LifecycleHours` e `PullRequestGoals__PickupHours`.

## PRs abertos há mais tempo

A lista mostra os PRs ainda ativos dos repositórios selecionados, criados no intervalo escolhido e abertos há **mais de 7 dias**, do mais antigo ao mais recente. A idade é calculada da criação até o momento da consulta; o agrupamento dos gráficos não altera a lista. Configure o limite em `PullRequestFlow:StaleDays` ou na variável `PullRequestFlow__StaleDays`. Os PRs reais incluem um link para o Azure DevOps.

## Entregas e aprovadores

A seção **Deploys em produção e PRs completados** compara deploys bem-sucedidos e PRs completados por dia, semana ou mês. Mostra também até 50 tentativas recentes de deploy (incluindo falhas) e 50 PRs completados, respeitando o período e o filtro de repositório.

O gráfico de **Aprovadores de pull requests** usa os votos de revisão registrados nos PRs completados no intervalo. Votos 10 (aprovado) ou 5 (aprovado com sugestões) contam uma vez por pessoa em cada PR; autores e grupos não contam.

## Aba Feature Flags

A visão de **Dívida de Feature Flags** mostra a quantidade de demandas abertas, sua idade desde a criação, a mais antiga e as candidatas à remoção. O gráfico semanal considera demandas que atendem ao critério de tag/título atual. Criações usam `System.CreatedDate`; para remoções, usa a data de encerramento ou de mudança de estado dos itens que hoje estão fechados, removidos ou em um estado final configurado. A série inclui o saldo anterior às últimas 12 semanas. É uma estimativa da dívida a partir dos work items disponíveis, não uma auditoria de reaberturas, tags históricas, itens excluídos ou flags efetivamente ativadas no código. Demandas sem data de criação válida entram no total de abertas, mas não na idade nem na série.

A aba é de revisão, não remove flags nem altera work items. Ela tem duas listas:

- **Lista de remoção de feature flags:** inclui demandas abertas cujo pai direto está atualmente em `Closed` por padrão e cujo fechamento ocorreu há **mais de 15 dias** (não exatamente 15). Se `Microsoft.VSTS.Common.ClosedDate` estiver ausente, usa `Microsoft.VSTS.Common.StateChangeDate`. Demandas sem pai legível ou sem data válida não são incluídas.
- **Demands abertas sem parent:** inclui demandas abertas sem vínculo com um pai. Uma demanda com vínculo a um pai inacessível não é considerada sem pai.

As duas listas excluem demandas em `Closed`, `Removed` ou nos estados de `ClosedStates`. Exigem uma tag inteira ou um trecho do título como `featureFlags`, `Feature Flags`, `feature-flag` ou `FF` (palavra inteira), sem distinguir maiúsculas e minúsculas. Mostram a pessoa atribuída à demanda (`System.AssignedTo`) ou **Não atribuído** quando o campo está vazio.

Os critérios ficam em `FeatureFlags` no appsettings: `WorkItemType`, `ClosedStates` e `DaysThreshold`. Você também pode usar `FeatureFlags__WorkItemType`, `FeatureFlags__ClosedStates__0` (outros estados em índices adicionais) e `FeatureFlags__DaysThreshold`. No modo demonstração a aba tem exemplos fictícios.

## Compilar e testar

```sh
dotnet build Engenharia.sln
dotnet test Engenharia.sln
```

Os testes não dependem de PAT nem consultam o Azure DevOps real.
