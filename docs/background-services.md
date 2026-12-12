# Serviços de usuário no macOS

O PostgreSQL 18 usa o cluster Homebrew existente e um plist explícito administrado pelo Homebrew Services. O InventoryAPI usa um LaunchAgent Aqua com a publicação Release `osx-arm64` dependente do runtime. Ambos operam como o usuário conectado. A API continua em `localhost:5080/7080`, com HTTP redirecionado para HTTPS. O PostgreSQL escuta TCP somente em `127.0.0.1:5432`.

A instalação, a troca de release, o registro e a parada exigem `--confirm`. Execute os blocos de ativação e reversão somente após aprovação explícita para as mudanças no host e a interrupção do banco. Os comandos pressupõem a raiz do repositório e uma sessão gráfica do mesmo usuário que possui o cluster.

## Serviço publicado e depuração simultânea

| Perfil | HTTP | HTTPS |
| --- | --- | --- |
| Serviço publicado | `http://localhost:5080` | `https://localhost:7080` |
| Desenvolvimento interativo | `http://localhost:5081` | `https://localhost:7081` |
| PostgreSQL | `127.0.0.1:5432` (TCP) | |

Para iniciar a instância do código-fonte, use o perfil nomeado na raiz do repositório:

```sh
dotnet run --project src/Inventory.API --launch-profile InventoryAPI
```

No VS Code, instale **C#** da Microsoft (`ms-dotnettools.csharp`) e deixe o SDK .NET 10 acessível ao comando `dotnet`. **C# Dev Kit** (`ms-dotnettools.csdevkit`) é opcional. Abra com `code .`, selecione **InventoryAPI (Development)** e pressione **F5**. O depurador compila o projeto em Debug e carrega as variáveis do mesmo perfil `InventoryAPI`. Para verificar breakpoints, marque uma linha no controller de saúde e solicite `https://localhost:7081/health`. Encerre a sessão pela interface de depuração ou use Ctrl-C na execução por terminal. [Depuração C# no VS Code](https://code.visualstudio.com/docs/csharp/debugger-settings)

O perfil do código-fonte define diretamente os endpoints Kestrel e mantém as duas portas em loopback. A release usa os endpoints de `appsettings.json` na sua própria pasta e mantém o certificado HTTPS confiável do mesmo usuário. O SDK usa `bin/Debug` para o F5. Os scripts de implantação escrevem em releases versionadas fora do repositório e controlam apenas o agente registrado. O próximo start ou restart da API publicada lê a seleção de release. O teste Production usa as portas 5080/7080 e requer a parada do agente da API. A instância interativa pode permanecer ativa em 5081/7081.

As duas APIs usam `ConnectionStrings:Inventory` com `inventory_dev` e `inventory_app` nessas configurações. O perfil interativo exige o destino `127.0.0.1:5432` e recusa a conexão de runtime de `inventory_test`, reservado à suíte. Logs, processos e portas são separados, mas dados, permissões de runtime e chave JWT são compartilhados. Escritas de uma instância aparecem na outra e tokens válidos para a configuração comum podem ser aceitos por ambas. O rate limit da API é por processo. Use dados sintéticos aprovados para ensaios de concorrência e autenticação.

Execute as duas versões juntas apenas quando ambas forem compatíveis com o schema aplicado e com o formato de dados que cada uma lê e escreve. Antes de uma mudança de schema, revise a migration e coordene o rollout. Use mudanças aditivas que ambas as versões suportem ou programe uma janela para parar as duas instâncias antes da alteração incompatível. A troca da release do executável não reverte schema nem dados. O serviço publicado não aplica migrations. O perfil local `InventoryAPI` aplica as migrations revisadas com o papel dedicado antes de iniciar.

## Pré-requisitos e implantação

- macOS ARM64 com `/usr/bin/python3` funcional, por meio do Xcode ou Command Line Tools já disponíveis.
- Homebrew PostgreSQL 18 e cluster existente em `/opt/homebrew/var/postgresql@18`. Confira o serviço canônico instalado em `/opt/homebrew/opt/postgresql@18/sh.brew.postgresql@18.plist`. O guia pressupõe a fórmula observada, cuja receita padrão usa `postgres -D` e um arquivo de log compartilhado. Revalide após atualizar Homebrew ou trocar a fórmula. [Comandos Homebrew Services](https://docs.brew.sh/Manpage#services-subcommand)
- SDK .NET 10 com a solução restaurada, inclusive o RID `osx-arm64`. O apphost tem ambos os frameworks compartilhados fixados em `10.0.15` sob `/usr/local/share/dotnet`. A ausência de qualquer um impede o início. Aprovar uma versão futura exige atualizar o pin e repetir as verificações de publicação e execução. [Política de seleção do runtime .NET](https://learn.microsoft.com/en-us/dotnet/core/versions/selection)
- Certificado HTTPS existente, confiável no cliente e acessível ao mesmo usuário na sessão Aqua. Confira com `dotnet dev-certs https --check --trust`. O teste HTTPS deve validar certificado e nome `localhost`. [Configuração HTTPS do Kestrel](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0)

Os arquivos operacionais ficam em `~/Library/Application Support/InventoryAPI`. `releases/` mantém cada publicação em diretório privado e `selection.json` registra a release escolhida e a anterior em uma única troca atômica. A API já em execução mantém seu diretório de trabalho. A publicação valida arquitetura, apphost, arquivos essenciais, runtimes e endpoints. A validação de prontidão depende do próximo início. Em caso de falha, selecione a release anterior e reinicie. Diretórios operacionais têm modo `0700`, arquivos privados têm modo `0600` e o apphost tem modo `0700`. O Homebrew instala sua cópia do plist com `0644`, contendo somente caminhos e política de execução.

```sh
scripts/services/deploy.sh --validate
```

A validação usa uma publicação descartável em `/private/tmp`. Se o projeto ainda não foi restaurado para ARM64, use `dotnet restore src/Inventory.API -r osx-arm64` com a fonte NuGet aprovada antes de repetir.

## Credenciais, ambiente e TLS

O agente usa Development explicitamente e reaproveita a chave JWT do User Secrets existente `InventoryAPI-local`. O ambiente do processo inclui HOME, PATH mínimo, locale, seleção do runtime e os dois marcadores ASP.NET Core/.NET. A API usa apenas `ConnectionStrings:Inventory` no startup com o perfil local `inventory_dev` / `inventory_app` e seu passfile absoluto. Os papéis de migração continuam destinados ao EF em operações separadas. A publicação e o startup executam exclusivamente a API.

User Secrets e o passfile são arquivos locais em texto simples. Mantenha-os com modo `0600`, sob o usuário correto, fora da árvore de implantação e do controle de versão. Restrinja escrita nos diretórios ancestrais. A pré-validação verifica propriedade, permissões e formato sem mostrar valores. A conta que executa a API também pode ler os arquivos de credenciais aos quais já tem acesso. Essa escolha mantém o carregamento não interativo, mas oferece a proteção das permissões da conta local. Uma ACL/Keychain específica para execução desassistida exigiria desenho e validação próprios. O certificado existente continua a depender do acesso ao chaveiro da sessão. [User Secrets no ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets?view=aspnetcore-10.0) · [Formato do passfile](https://www.postgresql.org/docs/18/libpq-pgpass.html)

Para rotação autorizada, use os fluxos dos guias de [autenticação](authentication.md) e [PostgreSQL](postgresql.md) sobre os arquivos existentes. Atualize a senha do papel de runtime e a linha correspondente do passfile de forma coordenada. A troca da chave JWT invalida os tokens anteriores. Reinicie e valide prontidão após a alteração. Preserve as credenciais de migração e teste.

O serviço de login destina-se ao ambiente Development local. Swagger, Scalar e OpenAPI seguem a política da aplicação. O comando opcional `production-check.sh --confirm` executa a release em Kestrel real, em primeiro plano e em Production, com as configurações de runtime necessárias fornecidas somente ao processo filho. Use-o durante uma janela de manutenção, sem a API registrada em execução. A conta local pode inspecionar seus próprios processos. Para um serviço Production real, selecione provedor de segredos e certificado próprios, com aprovação separada.

## Ativação no host

Antes de iniciar, registre os bancos, os papéis, os privilégios e as migrations existentes conforme o [guia PostgreSQL](postgresql.md). Use consultas de catálogos sem senhas e a conexão administrativa por socket. Guarde os resultados localmente e sem dados de usuários. Confirme que possui um backup recuperável do cluster. Anote os parâmetros da instância manual, o diretório de socket, as permissões e a origem real de `config_file` e `hba_file`. Preserve a configuração original antes da transição. O procedimento abaixo só lê PGDATA e escreve o novo HBA fora dele.

```sh
scripts/services/deploy.sh --validate
scripts/services/deploy.sh --confirm
scripts/services/install.sh --confirm
scripts/services/postgres.sh prepare --confirm
```

O `prepare` instala a cópia privada de referência e o HBA de serviço, verifica opções com `postgres -C` usando os mesmos argumentos do serviço e gera o plist. A linha de comando fixa o diretório de dados, o HBA, o socket privado estável, o listen, o SCRAM e as opções de log, com precedência sobre `postgresql.conf` e `postgresql.auto.conf`. A primeira regra HBA aplicável determina a autenticação. O arquivo conserva `peer` no socket para administração e usa SCRAM só nas combinações dedicadas em TCP. Verifique o HBA ativo antes da parada. Se o `cmp` falhar, revise as regras e interrompa o roteiro até confirmar a equivalência. [Precedência de configuração](https://www.postgresql.org/docs/18/config-setting.html) · [Regras HBA](https://www.postgresql.org/docs/18/auth-pg-hba-conf.html)

```sh
pgbin=/opt/homebrew/opt/postgresql@18/bin
pgdata=/opt/homebrew/var/postgresql@18
service_root="$HOME/Library/Application Support/InventoryAPI"
manual_socket=/private/tmp/inventory-pg.PZ3pmL
"$pgbin/pg_ctl" -D "$pgdata" status
/usr/sbin/lsof -nP -iTCP:5432 -sTCP:LISTEN
cmp -s "$manual_socket/pg_hba.conf" "$service_root/pg_hba.conf"
```

Só prossiga após confirmar que o PID atualmente associado a PGDATA é o servidor manual esperado, que o listener corresponde ao mesmo PID e que o HBA coincide. Se o socket tiver mudado, ajuste a variável para o caminho efetivamente aprovado. Faça e proteja a cópia de recuperação antes da parada. O arquivo é apenas o HBA validado e os comandos abaixo preservam as opções registradas nesta etapa.

```sh
umask 077
backup_hba="$(mktemp "$service_root/manual-hba.XXXXXX")"
cp "$manual_socket/pg_hba.conf" "$backup_hba"
printf 'Backup HBA para rollback em %s\n' "$backup_hba"

"$pgbin/pg_ctl" -D "$pgdata" -m fast -w -t 120 stop
scripts/services/postgres.sh start --confirm
scripts/services/start.sh --confirm
scripts/services/health.sh
```

O início do PostgreSQL recusa um cluster ativo, `postmaster.pid`, listener concorrente ou serviço conflitante. A trava de PGDATA também é aplicada pelo próprio PostgreSQL. O comando usa a opção Homebrew `--file` com o plist preparado. Evite o início ou reinício padrão do Homebrew, que pode aplicar a receita padrão e os fallbacks do cluster. Em caso de erro, inspecione `status.sh`, `logs.sh` e `pg_ctl status` antes de tentar novamente.

Após iniciar, consulte configurações efetivas pelo socket novo:

```sh
"$pgbin/psql" -X -w -h "$service_root/socket" -d postgres -v ON_ERROR_STOP=1 \
  -c "SELECT name,setting,source FROM pg_settings WHERE name IN ('config_file','data_directory','listen_addresses','port','hba_file','unix_socket_directories','password_encryption') ORDER BY name;" \
  -c "SELECT rule_number,type,database,user_name,address,auth_method,error IS NOT NULL AS invalid FROM pg_hba_file_rules ORDER BY rule_number;"
```

A sessão local da API pode iniciar enquanto o PostgreSQL ainda recupera o cluster. `/health` indica disponibilidade do processo e `/health/ready` retorna 503 até que a conexão de runtime funcione. A prontidão se recupera quando o banco voltar, sem reiniciar a API. O teste de início confere a origem do agente, os listeners associados ao processo supervisionado e o endpoint HTTPS.

## Operação e logs

| Comando relativo a `scripts/services/` | Comportamento |
| --- | --- |
| `deploy.sh --validate` | Publica e valida em diretório descartável. |
| `deploy.sh --confirm` | Seleciona uma nova release para o próximo início. |
| `install.sh --confirm` | Instala o LaunchAgent da API para login futuro. |
| `start.sh --confirm` | Carrega ou solicita início da API e verifica prontidão. |
| `stop.sh --confirm` | Retira a API da sessão atual e aguarda shutdown. O plist volta a carregar no login seguinte. |
| `restart.sh --confirm` | Para e inicia a API com a release selecionada. |
| `postgres.sh prepare\|start\|stop --confirm` | Prepara, inicia ou para o serviço PostgreSQL administrado por este projeto. |
| `status.sh` | Mostra o estado dos agentes e executa os checks HTTPS e TCP. |
| `health.sh` | Verifica liveness e readiness com certificado validado e consulta aceitação TCP do PostgreSQL. |
| `logs.sh` | Mostra as últimas linhas dos logs de lifecycle, stdout e stderr das duas aplicações. |
| `swagger.sh` e `scalar.sh` | Conferem HTTPS e abrem a documentação Development. |
| `rollback.sh --confirm` | Troca a seleção entre a release atual e a anterior. |
| `uninstall.sh --confirm` | Para e remove o plist da API. Preserva releases, logs, configuração, credenciais e banco. |

Saída 0 indica sucesso, 1 indica que os checks operacionais falharam e 2 indica pré-condição, erro de configuração ou falha de comando. O início pode retornar enquanto o banco ainda está indisponível, com código de falha e diagnóstico. Use `health.sh` novamente após o término da recuperação.

Os supervisores guardam eventos fixos de startup, shutdown, indisponibilidade de certificado, conflito de porta e falhas selecionadas. A saída bruta dos filhos é descartada após classificação, inclusive valores de requisição, consultas, mensagens de exceção e material sensível. Cada stream tem um arquivo de até 256 KiB mais duas gerações. Os arquivos são privados e não dependem de um agendador de rotação. A granularidade fica limitada aos eventos previstos. Para diagnosticar um caso fora dessa lista, use as sondagens por etapa e reproduza com dados sintéticos em um ambiente isolado.

O launchd dá pelo menos 30 segundos entre inícios e a supervisão permite até três tentativas numa janela de dez minutos. Depois de corrigir a causa, `start.sh --confirm` ou `postgres.sh start --confirm` volta a permitir tentativas quando o serviço estiver parado. A API recebe SIGTERM e o PostgreSQL usa shutdown rápido, que reverte transações abertas e encerra de forma limpa. [Ciclo de vida de LaunchAgents](https://developer.apple.com/library/archive/documentation/MacOSX/Conceptual/BPSystemStartup/Chapters/CreatingLaunchdJobs.html)

## Atualização e reversão

```sh
scripts/services/deploy.sh --validate
scripts/services/deploy.sh --confirm
scripts/services/restart.sh --confirm
scripts/services/health.sh
```

Para recuperar a publicação anterior:

```sh
scripts/services/rollback.sh --confirm
scripts/services/restart.sh --confirm
scripts/services/health.sh
```

As releases são retidas. Avalie o espaço antes de atualizações sucessivas e remova manualmente apenas releases que estejam fora da seleção atual e anterior e que nenhum processo esteja usando. Nenhum comando reverte migrations.
Registre o identificador apresentado por `deploy.sh` após cada implantação validada. Se houve mais de uma publicação sem reiniciar, use `scripts/services/rollback.sh ID-DA-RELEASE --confirm` com o identificador da última release que passou na aceitação.

Para voltar ao modo manual, use o backup HBA salvo e o log privado. Se a transição falhou antes de o Homebrew iniciar, confirme que o cluster e a porta estão livres antes de executar o início manual. O caminho gerado por `mktemp` neste bloco contém apenas caracteres seguros para o argumento `pg_ctl -o`.

```sh
scripts/services/stop.sh --confirm
scripts/services/postgres.sh stop --confirm
"$pgbin/pg_ctl" -D "$pgdata" status
/usr/sbin/lsof -nP -iTCP:5432 -sTCP:LISTEN
```

Confirme estado parado, ausência de listener e de `postmaster.pid`. Com `backup_hba` definido para a cópia criada antes da transição:

```sh
umask 077
rollback_socket="$(mktemp -d /private/tmp/inventory-pg.XXXXXX)"
cp "$backup_hba" "$rollback_socket/pg_hba.conf"
"$pgbin/pg_ctl" -D "$pgdata" -w -t 120 -l "$rollback_socket/postgres.log" \
  -o "-h 127.0.0.1 -p 5432 -k $rollback_socket -c hba_file=$rollback_socket/pg_hba.conf -c password_encryption=scram-sha-256" start
"$pgbin/pg_isready" -h 127.0.0.1 -p 5432
```

Verifique o histórico e as permissões antes de voltar a iniciar a API. O serviço anterior e o modo manual usam os mesmos dados e papéis. Preserve a cópia do HBA e os diretórios de serviço para diagnóstico. Para remover também o agente da API, execute `scripts/services/uninstall.sh --confirm`. Para retirar o registro Homebrew do banco, use `scripts/services/postgres.sh stop --confirm` enquanto ele ainda estiver operando em modo serviço, antes de iniciar manualmente. Para atualizar especificamente o controlador ou o plist, desinstale o agente da API e pare o PostgreSQL em modo serviço antes de reinstalar e executar `prepare` com a versão revisada.

## Diagnóstico

| Sintoma | Verificação |
| --- | --- |
| O agente consta no launchd, mas a API não serve HTTPS | Execute `status.sh` e `logs.sh`, confira os listeners e valide o certificado corrente com `dotnet dev-certs https --check --trust` na sessão Aqua. |
| Liveness retorna 200 e readiness retorna 503 | Confirme a aceitação TCP, o HBA efetivo e a entrada de `inventory_app` no passfile usando um editor local. A indisponibilidade temporária do banco mantém o processo da API em execução. |
| PostgreSQL não inicia depois de uma falha | Confira a propriedade do plist, o status do cluster, a porta e a presença de `postmaster.pid`. Um arquivo PID remanescente requer investigação antes de qualquer reinício ou limpeza. |
| Mudança de revisão do Homebrew ou do .NET | Valide a receita Homebrew instalada e a presença de ambos os runtimes fixados. Rode `deploy.sh --validate` antes de qualquer troca da seleção. |

## Aceitação no host

Depois de aprovar e executar a ativação, confirme cada item.

- [ ] Homebrew lista `postgresql@18` no domínio do usuário. O plist efetivamente carregado é `sh.brew.postgresql@18`; os argumentos lançam o controlador e o filho corresponde ao executável PostgreSQL 18 do Homebrew.
- [ ] O PID anterior parou antes do novo processo. Existe um único postmaster associado ao cluster e somente `127.0.0.1:5432` escuta TCP. `pg_settings` confirma a origem das opções e `pg_hba_file_rules` confirma regras sem erros. Confirme que combinações incorretas de papel e banco são rejeitadas.
- [ ] Bancos de Development e teste, proprietários, grants e os dois IDs de migration coincidem com o inventário pré-transição. Confirme que o runtime continua sem DDL ou acesso ao histórico de migração.
- [ ] O LaunchAgent API tem o label `com.inventoryapi.local.api` e foi carregado na sessão Aqua do usuário. O apphost ARM64 executa os dois frameworks instalados 10.0.15. Confira o manifesto selecionado e, se necessário, os mapeamentos do processo com `vmmap`, limitando a saída a caminhos das bibliotecas.
- [ ] `health.sh` obtém 200 nos dois checks com TLS validado. `curl -sS -o /dev/null -w '%{http_code}\n' http://localhost:5080/health` retorna 307. `swagger.sh`, `scalar.sh` e `curl -fsS -o /dev/null https://localhost:7080/openapi/v1.json` funcionam em Development.
- [ ] No Kestrel real em Production, pare o agente da API, rode `scripts/services/production-check.sh --confirm` em primeiro plano e verifique `/health` em HTTPS. Confirme HTTP 404 para `/openapi/v1.json`, `/swagger/index.html` e `/scalar/v1`. Encerre com Ctrl-C e restaure o agente Development.
- [ ] Em janela aprovada, valide stop e restart, serviço PostgreSQL temporariamente indisponível com liveness 200 e readiness 503, e retorno da prontidão após recuperação sem restart da API.
- [ ] Faça logout e login novamente. Os agentes iniciam na sessão gráfica, com ou sem terminal aberto. Durante sleep, conexões e prontidão podem ficar suspensas. Logout e shutdown encerram os serviços; acesso por SSH isolado não equivale a login Aqua.
- [ ] Plists e argumentos contêm caminhos e opções operacionais. Confirme permissões dos arquivos, ausência de segredos nos logs e retenção limitada durante ensaio de rotação.
- [ ] Ensaie a recuperação de release e a volta para PostgreSQL manual durante janela autorizada. Confirme dados, grants, HBA e prontidão após cada reversão.

### Aceitação da execução simultânea

Na validação isolada, o build passou e o TestServer confirmou os redirecionamentos para 7080 e 7081, as restrições de documentação em Production e os casos de configuração do banco. Um build Debug deixou todos os arquivos de uma publicação temporária idênticos. A execução relacional, a depuração no VS Code, o Kestrel real, os dois processos simultâneos e os clientes móveis aguardam o ensaio no host.

Com o serviço publicado aprovado e em execução, inicie a instância interativa pelo VS Code ou pelo comando do perfil. Execute os checks no Mac:

```sh
for profile in 5080:7080 5081:7081; do
  http_port=${profile%:*}
  https_port=${profile#*:}
  expected="307 https://localhost:$https_port/health"
  actual="$(curl -fsS -o /dev/null -w '%{http_code} %{redirect_url}' "http://localhost:$http_port/health")"
  test "$actual" = "$expected" || exit 1
  for route in health health/ready swagger/index.html scalar/v1 openapi/v1.json; do
    status="$(curl -sS -o /dev/null -w '%{http_code}' "https://localhost:$https_port/$route")"
    test "$status" = 200 || exit 1
  done
done
```

- [ ] Confira dois processos e quatro listeners de API limitados a loopback. Confirme HTTPS confiável, HTTP 307 para a porta do próprio perfil, health e readiness 200 e as três rotas de documentação Development.
- [ ] Verifique Breakpoints pelo F5 em 7081 e confirme que pausar o processo interativo não pausa o serviço em 7080. Pare o debug e verifique o serviço. Reinicie o debugger, pare ou reinicie somente o LaunchAgent com os comandos aprovados e confirme que 7081 continua respondendo.
- [ ] Confira `GET /api/users/me` retornando 401 sem JWT, nos dois perfis. Com uma conta sintética aprovada, use a autenticação do Swagger ou Scalar para confirmar 200 em ambos. Proteja a senha e o token durante o teste. Confirme o perfil de banco de runtime e a separação do banco de integração.
- [ ] Registre a seleção e os hashes dos arquivos da release ativa antes de um build Debug. Repita depois de salvar alterações e construir o projeto. Compare seleção, hashes, PID e respostas do serviço publicado.
- [ ] Execute o teste Kestrel Production de 7080 durante a janela aprovada e confirme as rotas de documentação retornando 404. Confirme que as mesmas rotas seguem em 200 na instância Development de 7081.
- [ ] Verifique as duas portas a partir de Mac Catalyst e do Simulador iOS com validação TLS ativa. [Procedimento de confiança do cliente móvel](inventory-mobile.md)
