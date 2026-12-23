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
  --env 'AZURE_DEVOPS_EXCLUDED_REPOSITORIES=repo-antigo,repo-arquivado' \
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
- **Project and Team (Read)** — `vso.project` (lista de times para o filtro de boards).
- **Build (Read)** — `vso.build` (execuções de build).
- **Work Items (Read)** — `vso.work` (Demand e seus itens pai para a aba Feature Flags).
- **Release (Read)** — `vso.release` (histórico de deploy e artefatos dos releases clássicos). Não é necessário dar acesso aos ambientes YAML.

A conta do PAT também precisa ter acesso ao projeto, aos repositórios, aos pipelines e aos ambientes consultados. O app não tem login próprio: não o exponha em rede sem autenticação e controle de acesso à frente dele.

O dashboard ignora repositórios que o Azure DevOps marca como desabilitados (`isDisabled`) ou em manutenção (`isInMaintenance`).

Para deixar outros repositórios fora do monitoramento, configure `AzureDevOps__ExcludedRepositories__0`, `AzureDevOps__ExcludedRepositories__1` etc., ou use `AZURE_DEVOPS_EXCLUDED_REPOSITORIES` com nomes ou IDs separados por vírgulas ou ponto e vírgula. As duas formas podem ser combinadas. A comparação é exata, sem distinguir maiúsculas e minúsculas, e ignora espaços nas extremidades de cada entrada. Por padrão, a lista está vazia.

Exemplo no bloco `env` do contêiner no Kubernetes:

```yaml
env:
  - name: AZURE_DEVOPS_EXCLUDED_REPOSITORIES
    value: "repo-antigo;repo-arquivado"
```

Reinicie a aplicação após alterar as variáveis. Os repositórios excluídos não aparecem no filtro nem nas métricas, incluindo deploys que puderem ser associados a eles. Listagens gerais da API ainda podem devolver registros desses repositórios; eles são descartados antes da coleta de detalhes por repositório.

### Carregamento e cache

Dashboard e Feature Flags abrem sem aguardar o Azure DevOps. A coleta em segundo plano pré-aquece as duas telas e só executa uma vez por recorte de datas. A página consulta o estado da coleta sem aguardar: recebe HTTP 202 enquanto ainda não há dados, mostra métricas básicas antes dos cálculos demorados e mantém o último resultado completo durante as atualizações. O horário indicado é o da última coleta completa bem-sucedida.

- `AzureDevOps__RefreshMinutes`: intervalo de atualização (padrão 5, entre 1 e 60). A janela padrão (últimos 30 dias) é compartilhada por subintervalos e filtros de repositório, camada e agrupamento. Janelas fora da padrão são coletadas sob demanda.
- `AzureDevOps__CacheMinutes`: tempo de cache do catálogo e dos pais de Feature Flags (padrão 5, entre 0 e 60; `0` desativa esse cache com prazo configurável). O cache é exclusivamente em memória: reiniciar o processo exige nova coleta.
- A coleta incremental reaproveita builds, pushes, tentativas de release e PRs completados, com sobreposição de dez minutos para absorver atrasos. Consulta novamente PRs ativos e busca deploys modificados, inclusive quando uma aprovação pós-deploy é decidida. Para PRs completados, alterações, linhas e medições de threads são reutilizadas pelo ID do PR e commit de merge; comparações de commits para lead time também são reutilizadas.
- `AzureDevOps__MaxConcurrency`: limite de chamadas HTTP simultâneas por instância (padrão 8, entre 1 e 32). HTTP 429 e 503 têm até três novas tentativas com espera exponencial, jitter e respeito ao `Retry-After`, dentro do timeout do cliente.

### Preferências dos filtros

Dashboard, Feature Flags e Stack tecnológico lembram separadamente os últimos filtros aplicados e a ordenação das tabelas que oferecem esse controle. As preferências ficam no navegador (`localStorage`), sem prazo de expiração definido pela aplicação. Elas são restauradas ao voltar à tela no mesmo navegador, perfil e endereço. Se a URL já especificar filtros ou ordenação, ela tem prioridade. Use **Limpar filtros** para voltar ao padrão e apagar as preferências daquela tela.

## Separar Frontend e Backend

Em **Camada**, **Todas** compara os indicadores, o DORA e as tendências sem somar Frontend e Backend. A tabela mostra Frontend apenas para repositórios cuja branch padrão contém uma das pastas configuradas. Se nenhum repositório do filtro tiver Frontend, o dashboard mostra somente Backend. Ao pesquisar repositórios, é possível adicionar todos os resultados visíveis sem perder a seleção anterior.

A coleta em segundo plano verifica a árvore da branch padrão sem baixar conteúdo de arquivos e guarda o resultado em memória por seis horas. Quando a árvore estiver indisponível, a classificação usa como evidência os PRs, builds e deploys do recorte.

- **PRs:** arquivos na pasta `Angular`, em qualquer nível do repositório, contam como Frontend; todos os demais, como Backend. A comparação é por nome completo da pasta, sem distinção de maiúsculas e minúsculas. Para outros nomes, configure `AzureDevOps:FrontendFolders` (padrão: `["Angular"]`). A classificação usa os caminhos da última iteração do PR. Um PR que altera as duas camadas conta uma vez em cada uma, com suas respectivas linhas. PRs sem caminhos disponíveis ou acima do limite de 500 arquivos ficam em Backend sem medição de linhas.
- **Builds e releases clássicos:** em repositórios com Frontend, se o nome da definição ou, no caso de releases, o nome do ambiente contiver `angular`, `front` ou `web` (sem distinção de maiúsculas e minúsculas), o evento conta como Frontend; os demais ficam em Backend. Ambientes de produção ainda precisam constar em `ProductionEnvironments`. O lead time só correlaciona merges e deploys da mesma camada. Deploys sem repositório reconhecido entram nos indicadores apenas sem filtro de repositório.
- **Pushes:** ficam em Backend porque a consulta não traz os caminhos alterados. O ranking de pushes, por isso, não tem dados de Frontend.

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

Nos releases clássicos, tentativas canceladas ou abandonadas e tentativas com aprovação pré-deploy rejeitada ficam fora das métricas e dos detalhes de entrega. Nas demais tentativas, uma rejeição **manual pós-deploy** conta como falha na data da primeira rejeição. Quando o status é `succeeded`, a tentativa fica fora das métricas enquanto houver aprovação manual sem decisão; com todas aprovadas, conta como sucesso na data da última aprovação. Aprovações automáticas pós-deploy são ignoradas; sem aprovações manuais, o sucesso usa o horário de término do deploy.

- **Frequência de deploy:** deploys clássicos bem-sucedidos em PRD por dia corrido do intervalo (inclusive em agrupamentos parciais).
- **Taxa de falha de mudanças:** rejeições manuais pós-deploy divididas pela soma de sucessos e rejeições manuais pós-deploy. Falhas de execução sem rejeição continuam visíveis nos detalhes de entrega, mas não entram no numerador nem no denominador. O nome da branch (incluindo hotfix e rollback) não determina falha.
- **MTTR:** média do tempo entre a rejeição manual e o próximo deploy bem-sucedido do mesmo repositório, pipeline e ambiente. A recuperação pode ocorrer após o período filtrado; rejeições sem recuperação observada ficam fora da média.

As faixas do preview são referências heurísticas (Elite/Alta/Média/Baixa), não uma classificação oficial do time. Frequência: ≥1/dia, ≥1/semana, ≥1/mês de 30 dias, abaixo disso. Lead time: <24 h, <7 dias, <30 dias, acima. Falha: ≤5%, ≤10%, ≤15%, acima. MTTR: <1 h, <24 h, <7 dias, acima.

## Aprovações pós-deploy pendentes

O quadro abaixo de DORA mostra a fila atual de aprovações manuais pós-deploy em ambientes de produção configurados. Cada linha representa uma etapa de um release clássico (release, ambiente e tentativa), agrupa os aprovadores pendentes e calcula a espera desde a criação da aprovação pendente mais antiga. Os filtros de repositório e camada se aplicam; o período não. Releases sem repositório identificável aparecem apenas quando nenhum repositório está selecionado.

O aviso visual aparece após 24 horas por padrão. Use `AzureDevOps__PendingPostDeployWarningHours` para definir outro limite em horas. A fila é consultada em segundo plano com o mesmo escopo **Release (Read)**, não envia notificações e não inclui aprovações de pipelines YAML. Aprovações pendentes não são classificadas como falhas.

## Mudanças aguardando produção

Usa a branch padrão se for `main` ou `master`; caso contrário, procura `main` e depois `master`. Conta os commits alcançáveis na branch mas não no commit do artefato Build do último deploy clássico bem-sucedido no ambiente de produção configurado. Se a listagem não confirmar o resultado para dois commits diferentes, consulta a diferença entre os commits no Git para obter a contagem. A tabela respeita os repositórios selecionados e é independente do período e da camada: o histórico e a branch são do repositório inteiro. **Dias sem publicar em PRD** conta os dias corridos em UTC desde o primeiro commit pendente posterior ao último deploy bem-sucedido. Por exemplo, se um commit de 05/12 foi publicado em 08/12 e outro de 10/12 não foi publicado, a espera começa em 10/12. Se a data não puder ser obtida dos commits, a tabela usa e sinaliza a data do primeiro merge posterior comprovadamente na branch e ausente do commit publicado. Sem deploy associado ao repositório, a espera começa no commit mais antigo da branch e a tabela indica **Sem deploy registrado**. Quando não for possível confirmar a contagem, a interface indica comparação indisponível, em vez de assumir zero. Deploys YAML, artefatos não identificados e cherry-picks não são inferidos.

A coleta ocorre em segundo plano. A primeira consulta lê o histórico de deploys para não confundir um deploy antigo com ausência de deploy; a atualização seguinte busca apenas tentativas modificadas. O histórico e as comparações por par de commits ficam em memória.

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

A seção **Deploys em produção e PRs completados** compara deploys bem-sucedidos e PRs completados por dia, semana ou mês. As tabelas incluem todas as tentativas de deploy elegíveis (inclusive falhas) e todos os PRs completados no recorte, do mais recente ao mais antigo. Cada tabela tem paginação independente de 20, 50 ou 100 itens por página, respeitando os filtros de período, repositório e camada.

O gráfico de **Aprovadores de pull requests** usa os votos de revisão registrados nos PRs completados no intervalo. Votos 10 (aprovado) ou 5 (aprovado com sugestões) contam uma vez por pessoa em cada PR; autores e grupos não contam.

## Aba Feature Flags

O filtro **Nome da demanda** busca por trecho do título, sem distinguir maiúsculas de minúsculas nem acentos, ou pelo ID exato. Ele pode ser combinado com **Responsável** e **Boards** e se aplica às duas listas e à dívida de Feature Flags.

A visão de **Dívida de Feature Flags** mostra a quantidade de demandas abertas, sua idade desde a criação, a mais antiga e as candidatas à remoção. O gráfico semanal considera demandas que atendem ao critério atual de título, tags ou descrição. Criações usam `System.CreatedDate`; para remoções, usa a data de encerramento ou de mudança de estado dos itens que hoje estão fechados, removidos ou em um estado final configurado. A série inclui o saldo anterior às últimas 12 semanas. É uma estimativa da dívida a partir dos work items disponíveis, não uma auditoria de reaberturas, tags históricas, itens excluídos ou flags efetivamente ativadas no código. Demandas sem data de criação válida entram no total de abertas, mas não na idade nem na série.

A aba é de revisão, não remove flags nem altera work items. Ela tem duas listas:

- **Lista de remoção de feature flags:** inclui demandas abertas cujo pai direto está atualmente em `Closed` por padrão e cujo fechamento ocorreu há **mais de 15 dias** (não exatamente 15). Sem pai, aplica o mesmo critério a todos os itens com vínculo direto `Related`, mostra esses itens como **Relacionado** e usa o fechamento mais recente na tabela. O pai tem prioridade quando ambos os vínculos existem. Se `Microsoft.VSTS.Common.ClosedDate` estiver ausente, usa `Microsoft.VSTS.Common.StateChangeDate`. Um item de referência inacessível ou sem data válida impede a inclusão na fila.
- **Demandas abertas sem item pai ou relacionado:** inclui apenas demandas abertas sem vínculo `Parent` nem `Related`, mesmo que um item vinculado não possa ser consultado.

As duas listas excluem demandas em `Closed`, `Removed` ou nos estados de `ClosedStates`. Buscam `Flag` ou `Flags` no título, nas tags e no texto da descrição (`System.Description`, sem HTML), sem distinguir maiúsculas ou acentos. Incluem formas como `FeatureFlag` e `flag-x`, mas não palavras como `flagged`. `FF` continua aceito como palavra inteira no título e na descrição, ou como tag própria. Como a busca é textual, uma menção a “flag” fora do contexto de Feature Flags também pode entrar. O WIQL pagina todos os itens do tipo configurado para não depender da tokenização do texto rico no Azure DevOps. As listas mostram a pessoa atribuída à demanda (`System.AssignedTo`) ou **Não atribuído** quando o campo está vazio.

Os critérios ficam em `FeatureFlags` no appsettings: `WorkItemType`, `ClosedStates` e `DaysThreshold`. Você também pode usar `FeatureFlags__WorkItemType`, `FeatureFlags__ClosedStates__0` (outros estados em índices adicionais) e `FeatureFlags__DaysThreshold`. No modo demonstração a aba tem exemplos fictícios.

O filtro **Boards** usa os times do projeto do Azure DevOps. Uma demanda entra nos boards cujas áreas configuradas correspondam a `System.AreaPath`, incluindo subáreas somente quando o time assim o configurar. Uma demanda em mais de um board não é duplicada. O botão **Todos** marca todos os boards, inclusive os ocultos pela busca. Se todos já estiverem marcados, desmarca todos e remove o filtro de board. O filtro combina com **Responsável**, atualiza as duas listas, os cartões e o gráfico de dívida e fica na URL.

Deixe `FeatureFlags:Teams` vazio para listar todos os times (e incluir os itens sem board quando não houver seleção) ou especifique uma lista de nomes de times para carregar somente suas áreas. Por variáveis de ambiente, use `FeatureFlags__Teams__0`, `FeatureFlags__Teams__1` etc. Se o diretório de boards estiver indisponível, as listas gerais continuam disponíveis sem filtro por board.

## Aba Stack tecnológico

Clique em uma barra para filtrar por categoria; clique novamente na barra ativa ou remova o filtro pelo marcador acima dos gráficos. Filtros de gráficos diferentes são combinados e cada gráfico mostra as opções disponíveis considerando os demais filtros. As seleções são lembradas pelo navegador e podem ser apagadas em **Limpar filtros**.

A aba **Stack tecnológico** (`/tecnologia`) inventaria os repositórios monitorados (exclui inativos e os de `AzureDevOps:ExcludedRepositories`). Os filtros atualizam a tabela e os gráficos de modelos de branch, tipos de pipeline, hospedagem, versões .NET e versões do Angular. O primeiro acesso inicia a coleta em segundo plano; o snapshot em memória é renovado sob demanda a cada seis horas por padrão, sem bloquear a navegação. A coleta usa **Code (Read)**, **Build (Read)** e **Release (Read)** e os mesmos limites de concorrência das demais chamadas ao Azure DevOps.

- **Modelo de branches:** classifica como **GitFlow** se houver pelo menos uma branch `develop`, `development`, `staging`, `release` ou `release/*`, sem distinguir maiúsculas de minúsculas. Sem essas branches, classifica como **Trunk-based**; a presença de `main` ou `master` não altera a regra. **Indefinido** significa que a lista de branches não pôde ser consultada. Destinos dos PRs completados nos últimos 90 dias e a mediana entre criação e fechamento desses PRs são apenas informativos.
- **.NET:** lê TFMs (*Target Framework Monikers*, como `net8.0` para .NET 8) de `*.csproj` e `Directory.Build.props`, a versão de SDK de `global.json` e tags literais de imagens base oficiais em `Dockerfile*`, na branch padrão. Um TFM identifica o alvo de compilação, não o SDK ou runtime instalado. A coleta não executa MSBuild nem resolve propriedades.
- **Angular:** lê `@angular/core` em `package.json` da raiz e de pastas Frontend configuradas; se o `package-lock.json` correspondente estiver disponível, mostra a versão resolvida e a faixa declarada. Não interpreta outros gerenciadores de pacotes; faixas ambíguas sem lock ficam com suporte indeterminado.
- **Pipeline:** mostra **YAML** para definições YAML ou arquivos `azure-pipelines*.yml/yaml`, **Clássico** para definições visuais de build ou releases clássicos vinculados por um artefato de build do projeto, **YAML + Clássico** se encontrar os dois, e **Sem pipeline** se não detectar nenhum. A leitura de detalhes se limita aos releases vinculados a repositórios monitorados e compartilha o cache do inventário.
- **Hospedagem:** mostra **Cloud (Kubernetes)** se a branch padrão do repositório contiver um arquivo `Dockerfile*` **e** uma pasta chamada `k8s` (em qualquer nível), **ou** se um release clássico vinculado por artefato de build contiver uma tarefa habilitada Kubernetes, KubernetesManifest ou HelmDeploy. A coleta examina também os Task Groups habilitados, inclusive aninhados, na versão referenciada. Para lê-los, o PAT precisa de **Task Groups (Read)** (`vso.taskgroups_read`), além das permissões acima. O inventário reutiliza as respostas de Task Groups durante cada coleta. Quando não consegue ler um grupo ou sua versão, mostra o motivo a verificar em **Sinais**, sem contá-lo como evidência. Sem evidência o resultado é **On-premise**; isso não comprova a localização, o provedor ou um deploy ativo. YAML do pipeline, Dockerfile sozinho e outros manifestos não classificam a hospedagem por si só.
- **Suporte:** compara as versões com `Technology:DotNetEndOfSupport` e `Technology:AngularEndOfSupport` (chaves como `8.0` e `21`, valores `AAAA-MM-DD`), com padrões de [Microsoft](https://dotnet.microsoft.com/platform/support/policy/dotnet-core) e [Angular](https://angular.dev/reference/releases). Datas do Angular publicadas apenas por mês usam o último dia do mês; majors Angular 2–19 sem data própria estão fora de suporte após novembro de 2026. .NET Framework é marcado separadamente; .NET Standard é uma especificação, não um runtime. Uma versão fora de suporte gera alerta mesmo se houver outra em suporte no mesmo repositório.
- **Tecnologias:** reconhece OpenTelemetry, MassTransit e Azure App Configuration por pacotes declarados em `.csproj`, `Directory.Packages.props` e `package.json` da raiz ou das pastas Frontend configuradas. Também reconhece OpenTelemetry pela chave `OpenTelemetry` em `appsettings*.json` em qualquer pasta da branch padrão, mesmo sem pacote declarado. Mostra o arquivo de origem e, para pacotes, as versões ou faixas declaradas. Não exibe valores de configuração nem confirma uso em execução. Não avalia propriedades ou condições do MSBuild nem dependências transitivas. Selecionar tecnologias mostra repositórios com **pelo menos uma** delas; sem seleção, também aparecem repositórios sem correspondências.

Use `Technology__RefreshHours` para ajustar o intervalo da coleta e `Technology__LookbackDays` para ajustar a janela das estatísticas de PRs. `Technology__MaxProjectsPerRepository`, `Technology__MaxOtherManifestsPerRepository`, `Technology__MaxAppSettingsPerRepository` e `Technology__MaxManifestBytes` limitam as leituras (30 projetos, 20 outros manifestos mais os locks associados, 20 arquivos appsettings por repositório e 2 MiB por arquivo por padrão). Arquivos ignorados por limite ou falha são sinalizados como leitura parcial.

Para ampliar o catálogo, configure `Technology:Catalog` em `appsettings.json` com objetos `{"Name":"Mensageria","Packages":["RabbitMQ.Client","npm:amqplib"]}`, ou use variáveis de ambiente. Os formatos abaixo são combinados com os padrões; nomes repetidos são agrupados, sem distinguir maiúsculas de minúsculas. Um padrão sem prefixo é NuGet; use `npm:` para npm. Um `*` final indica correspondência por prefixo de pacote; sem `*`, o nome deve ser exato. O padrão `appsettings:<Chave>` compara o nome completo de uma propriedade JSON, sem distinguir maiúsculas, inclusive em objetos aninhados. Aceita comentários e vírgulas finais. Reinicie a aplicação após mudar as variáveis.

Exemplo de configuração em Kubernetes:

```yaml
env:
  - name: Technology__Catalog__0__Name
    value: "Mensageria"
  - name: Technology__Catalog__0__Packages__0
    value: "RabbitMQ.Client"
  - name: Technology__Catalog__0__Packages__1
    value: "npm:amqplib"
  - name: STACK_TECHNOLOGIES
    value: "OpenTelemetry=OpenTelemetry*,npm:@opentelemetry/*,appsettings:OpenTelemetry;MassTransit=MassTransit*;Azure App Configuration=Microsoft.Extensions.Configuration.AzureAppConfiguration,Microsoft.Azure.AppConfiguration.AspNetCore,npm:@azure/app-configuration"
```

## Compilar e testar

```sh
dotnet build Engenharia.sln
dotnet test Engenharia.sln
```

Os testes não dependem de PAT nem consultam o Azure DevOps real.
