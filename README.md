# Métricas de engenharia · Azure DevOps

Dashboard em ASP.NET Core 8 (Razor Pages) para acompanhar pull requests, atividade Git, builds e deploys em produção. A interface é em português. Filtre por datas e por um repositório ou por todos; agrupe a tendência diária, semanal ou mensalmente e escolha qual indicador exibir no gráfico.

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
read -rsp 'PAT do Azure DevOps: ' AzureDevOps__Pat; echo
export AzureDevOps__Pat

dotnet run --project Dashboard --urls http://localhost:5000
```

Para usar apenas um nome via variáveis, defina o segundo valor como vazio. Para mais nomes, adicione novos índices à lista. Não armazene PATs no repositório nem os exponha ao navegador. Crie um PAT com validade limitada para a organização, com os escopos:

- **Code (Read)** — `vso.code` (repositórios, PRs e pushes).
- **Build (Read)** — `vso.build` (execuções de build).
- **Environment (Read & manage)** — `vso.environment_manage` (escopo exigido pela API de ambientes e histórico de deploy; o dashboard só faz leitura).

A conta do PAT também precisa ter acesso ao projeto, aos repositórios, aos pipelines e aos ambientes consultados. O app não tem login próprio: não o exponha em rede sem autenticação e controle de acesso à frente dele.

## Como são calculadas as métricas

| Indicador | Regra |
| --- | --- |
| PRs abertos | Pull requests criados no período, independentemente do estado atual. |
| PRs completados | Pull requests com status `completed` e fechamento no período, mesmo que criados antes. |
| Tempo médio em aberto | Horas entre criação e fechamento para PRs completados ou abandonados, fechados no período. PRs ainda ativos não entram na média. |
| Repositórios mais alterados | O gráfico exibe até oito repositórios com mais operações de Git push no período (não linhas modificadas nem número de commits). |
| Duração média de build | Minutos entre início e término de execuções concluídas no período, sem o tempo em fila, atribuídas ao repositório primário Azure Repos Git do build. |
| Deploys em PRD | Registros de deploy YAML com status `succeeded` e término no período nos ambientes configurados. Cada registro bem-sucedido conta uma vez. Releases clássicos não são incluídos. |

Os deploys são associados ao repositório primário do build por meio do plano ou da execução proprietária. Deploys sem associação conhecida entram apenas no total com **Todos os repositórios**. Se nenhum ambiente configurado for encontrado, a métrica de PRD aparece como indisponível. As médias gerais são ponderadas pelo número de eventos, não pela quantidade de repositórios. As datas são inclusivas, em UTC, e o intervalo é de até 366 dias. A semana começa na segunda-feira.

## Compilar e testar

```sh
dotnet build Engenharia.sln
dotnet test Engenharia.sln
```

Os testes não dependem de PAT nem consultam o Azure DevOps real.
