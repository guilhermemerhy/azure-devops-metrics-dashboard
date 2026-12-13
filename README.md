# Métricas de engenharia · Azure DevOps

Dashboard em ASP.NET Core 8 (Razor Pages) para acompanhar pull requests, atividade Git, builds, deploys em produção e revisar candidatas à remoção de feature flags. A interface é em português. Filtre por datas e digite o nome para selecionar um ou mais repositórios; sem seleção, todos são incluídos. Agrupe a tendência por dia, semana ou mês.

## Executar em demonstração

Instale o [SDK do .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0). Na raiz do projeto:

```sh
dotnet run --project Dashboard --urls http://localhost:5000
```

Acesse [localhost:5000](http://localhost:5000). O modo demonstração vem habilitado e usa dados fictícios, sem credenciais. Os gráficos usam Chart.js via CDN; se a CDN estiver inacessível, os cartões e a tabela continuam disponíveis.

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
- **Environment (Read & manage)** — `vso.environment_manage` (escopo exigido pela API de ambientes e histórico de deploy; o dashboard só faz leitura).

A conta do PAT também precisa ter acesso ao projeto, aos repositórios, aos pipelines e aos ambientes consultados. O app não tem login próprio: não o exponha em rede sem autenticação e controle de acesso à frente dele.

## Como são calculadas as métricas

| Indicador | Regra |
| --- | --- |
| PRs abertos | Pull requests criados no período, independentemente do estado atual. |
| PRs completados | Pull requests com status `completed` e fechamento no período, mesmo que criados antes. |
| Tempo médio em aberto | Horas entre criação e fechamento para PRs completados ou abandonados, fechados no período. PRs ainda ativos não entram na média. |
| Média de linhas alteradas por PR | Para PRs criados no período, soma de linhas adicionadas e removidas na última iteração comparada com o commit em comum, dividida pelos PRs que puderam ser medidos. Uma linha substituída conta como uma remoção e uma adição. |
| Repositórios mais alterados | O gráfico exibe até oito repositórios com mais operações de Git push no período (não linhas modificadas nem número de commits). |
| Duração média de build | Minutos entre início e término de execuções concluídas no período, sem o tempo em fila, atribuídas ao repositório primário Azure Repos Git do build. |
| Deploys em PRD | Registros de deploy YAML com status `succeeded` e término no período nos ambientes configurados. Cada registro bem-sucedido conta uma vez. Releases clássicos não são incluídos. |

Os deploys são associados ao repositório primário do build por meio do plano ou da execução proprietária. Deploys sem associação conhecida entram apenas no total com **Todos os repositórios**. Se nenhum ambiente configurado for encontrado, a métrica de PRD aparece como indisponível. As médias gerais são ponderadas pelo número de eventos, não pela quantidade de repositórios. As datas são inclusivas, em UTC, e o intervalo é de até 366 dias. A semana começa na segunda-feira.

A média de linhas usa a API de iterações e alterações do PR (`$compareTo=0`) e busca os blobs necessários para calcular o diff por linha. Arquivos binários, ponteiros Git LFS, links simbólicos e submódulos não contam. São considerados textos UTF-8 ou com BOM, ignorando diferenças apenas no terminador de linha. PRs sem diff acessível ou acima dos limites de cálculo (500 arquivos, 1 MiB por blob ou mais de 4.000 edições em um arquivo com mudanças dos dois lados após aparar prefixo e sufixo comuns) ficam fora da média; o dashboard indica a cobertura. PRs medidos com zero linhas alteradas entram na média.

## Aba Feature Flags

A lista é de revisão, não remove flags nem altera work items. Por padrão, inclui todos os `Demand` cujo pai direto está atualmente em `Closed` e cujo fechamento ocorreu há **mais de 15 dias** (não exatamente 15). Se `Microsoft.VSTS.Common.ClosedDate` estiver ausente, usa `Microsoft.VSTS.Common.StateChangeDate`. Demandas sem pai legível ou sem data válida não são incluídas; o estado da própria demanda não é um filtro.

Os critérios ficam em `FeatureFlags` no appsettings: `WorkItemType`, `ClosedStates` e `DaysThreshold`. Você também pode usar `FeatureFlags__WorkItemType`, `FeatureFlags__ClosedStates__0` (outros estados em índices adicionais) e `FeatureFlags__DaysThreshold`. No modo demonstração a aba tem exemplos fictícios.

## Compilar e testar

```sh
dotnet build Engenharia.sln
dotnet test Engenharia.sln
```

Os testes não dependem de PAT nem consultam o Azure DevOps real.
