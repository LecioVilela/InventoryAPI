# PostgreSQL local

Use PostgreSQL 18 em loopback e o SDK .NET 10. No macOS, reutilize o cluster do Homebrew. No Windows, reutilize a instalação local e aplique as mesmas restrições TCP e de papéis com as ferramentas da instalação. O perfil local verifica o histórico do EF Core antes de aceitar requisições.

## Inspeção e execução temporária no macOS

Na raiz do repositório, usando o terminal macOS:

```sh
pgbin="$(brew --prefix postgresql@18)/bin"
pgdata="$(brew --prefix)/var/postgresql@18"
"$pgbin/postgres" --version
"$pgbin/pg_ctl" status -D "$pgdata"
brew services list
lsof -nP -iTCP:5432 -sTCP:LISTEN
```

Se o cluster estiver parado, com autorização para iniciar temporariamente e a porta 5432 livre, use este comando. Ele seleciona o arquivo HBA do projeto apenas para esse processo. O socket Unix fica em um diretório privado e autentica o administrador local com `peer`. Os papéis do InventoryAPI usam TCP com SCRAM.

```sh
inventory_socket="$(mktemp -d /tmp/inventory-pg.XXXXXX)"
cp scripts/postgresql/pg_hba.inventory.conf "$inventory_socket/pg_hba.conf"
"$pgbin/pg_ctl" -D "$pgdata" -w -l "$inventory_socket/postgres.log" \
  -o "-h 127.0.0.1 -p 5432 -k $inventory_socket -c hba_file=$inventory_socket/pg_hba.conf -c password_encryption=scram-sha-256" start
```

Para um cluster ativo, confirme `listen_addresses`, as regras de `pg_hba_file_rules` e a disponibilidade dos nomes usando o administrador já autorizado. O PostgreSQL usa a primeira regra HBA correspondente. Aplique as permissões SCRAM e as rejeições dos papéis dedicados antes de qualquer regra genérica. No Windows, use apenas as regras TCP do exemplo e a autenticação administrativa da instalação. Preserve os bancos e a configuração dos demais projetos. [Autenticação no PostgreSQL 18](https://www.postgresql.org/docs/18/auth-pg-hba-conf.html)

## Provisionar os bancos

Use o administrador do cluster. No macOS, reutilize as variáveis do início temporário. Se qualquer nome proposto existir, inspecione o recurso antes de prosseguir.

```sh
"$pgbin/psql" -X -h "$inventory_socket" -d postgres -c \
  "SELECT datname FROM pg_database WHERE datname IN ('inventory_dev','inventory_test');" -c \
  "SELECT rolname FROM pg_roles WHERE rolname IN ('inventory_app','inventory_migrator','inventory_test_app','inventory_test_migrator');"
"$pgbin/psql" -X -h "$inventory_socket" -d postgres -f scripts/postgresql/provision.sql
```

O script verifica colisões e solicita quatro senhas distintas com `psql \password`. Escolha senhas no gerenciador de credenciais e use os prompts. A criação de bancos ocorre fora da transação de papéis. Se houver erro após o commit dos papéis, inspecione o que foi criado antes de retomar manualmente.

| Banco | Runtime | Migrations |
| --- | --- | --- |
| `inventory_dev` | `inventory_app` | `inventory_migrator` |
| `inventory_test` | `inventory_test_app` | `inventory_test_migrator` |

Cada runtime tem `CONNECT` no banco correspondente e `USAGE` no schema `inventory`. Cada migrator é proprietário de `inventory` e `inventory_migrations` no próprio banco. As migrations futuras devem conceder explicitamente ao runtime os privilégios de tabela ou sequência exigidos por cada caso de uso. O histórico do EF fica em `inventory_migrations.__EFMigrationsHistory`. O administrador mantém a propriedade dos bancos, e os quatro papéis têm privilégios administrativos desabilitados.

## Credenciais e configuração

Armazene as senhas fora do repositório em um arquivo PostgreSQL de senhas com acesso exclusivo ao seu usuário. Use permissões `0600` no macOS e restrinja a ACL ao usuário no Windows. Edite o arquivo diretamente com um editor local. O formato de cada linha é `host:port:database:user:password`. Escape `:` e `\` nos valores com uma barra invertida. [Formato do arquivo de senhas](https://www.postgresql.org/docs/18/libpq-pgpass.html)

Registre em User Secrets as strings com o caminho absoluto do arquivo, sem a senha. Substitua o caminho de exemplo em cada entrada. User Secrets tem escopo local e armazena os valores em texto simples.

```sh
dotnet user-secrets set --project src/Inventory.API ConnectionStrings:Inventory \
  'Host=127.0.0.1;Database=inventory_dev;Username=inventory_app;Passfile=/absolute/path/to/inventory.pgpass'
dotnet user-secrets set --project src/Inventory.API ConnectionStrings:InventoryMigrations \
  'Host=127.0.0.1;Database=inventory_dev;Username=inventory_migrator;Passfile=/absolute/path/to/inventory.pgpass'
dotnet user-secrets set --project src/Inventory.API ConnectionStrings:InventoryTest \
  'Host=127.0.0.1;Database=inventory_test;Username=inventory_test_app;Passfile=/absolute/path/to/inventory.pgpass'
dotnet user-secrets set --project src/Inventory.API ConnectionStrings:InventoryTestMigrations \
  'Host=127.0.0.1;Database=inventory_test;Username=inventory_test_migrator;Passfile=/absolute/path/to/inventory.pgpass'
```

O perfil local usa `ConnectionStrings:InventoryMigrations` durante a inicialização e `ConnectionStrings:Inventory` nas requisições. As variáveis `ConnectionStrings__Inventory` e `ConnectionStrings__InventoryMigrations` permitem que um provedor seguro entregue essas configurações a cada processo. O contexto tem escopo de requisição, timeout de conexão de 5 segundos e timeout de comando de 15 segundos. O registro de parâmetros e detalhes sensíveis fica desabilitado.

## Fluxo de migrations

Execute a partir da raiz. O primeiro comando restaura a ferramenta local da solução.

```sh
dotnet tool restore
dotnet ef migrations list --no-connect --project src/Inventory.Infrastructure --startup-project src/Inventory.API
dotnet ef migrations has-pending-model-changes --project src/Inventory.Infrastructure --startup-project src/Inventory.API
```

O perfil InventoryAPI ativa `Inventory:ApplyLocalMigrations` em Development. Tanto o F5 quanto `dotnet run` em `src/Inventory.API` verificam as migrations antes de abrir as portas. Configure as duas conexões de desenvolvimento em `127.0.0.1:5432`. O processo usa o papel de migração em um contexto separado. O serviço publicado e os ambientes de produção ficam fora desse fluxo.

Para uma mudança de modelo, gere a migration durante o desenvolvimento, revise o SQL e o snapshot e inclua o ID aditivo revisado em `LocalMigrations.Reviewed`. Preserve as migrations já aplicadas. Operações destrutivas exigem aprovação específica. Valide primeiro com `./scripts/test-postgres.sh`.

```sh
dotnet ef migrations add NomeDaMudanca --output-dir Persistence/Migrations --project src/Inventory.Infrastructure --startup-project src/Inventory.API
dotnet ef migrations script --idempotent --project src/Inventory.Infrastructure --startup-project src/Inventory.API
```

Após a revisão e o registro do ID, execute a suíte e, se ela passar, inicie a API. Para aplicar migrations já revisadas, comece aqui.

```sh
./scripts/test-postgres.sh && \
dotnet run --project src/Inventory.API --launch-profile InventoryAPI
```

Em outro terminal, consulte o estado das migrations.

```sh
dotnet ef migrations list --project src/Inventory.Infrastructure --startup-project src/Inventory.API
```

Após a primeira migration, consulte o histórico como migrator:

```sh
"$pgbin/psql" -X -W -h 127.0.0.1 -d inventory_dev -U inventory_migrator \
  -c 'SELECT "MigrationId", "ProductVersion" FROM inventory_migrations."__EFMigrationsHistory" ORDER BY "MigrationId";'
```

Se a inicialização parar, confira as credenciais, o histórico, a branch e os IDs revisados. Corrija a divergência antes de reiniciar. Se uma coluna faltar apesar do histórico atualizado, verifique o banco e o schema efetivos antes de preparar uma migration corretiva.

## Verificação e diagnóstico

```sh
dotnet restore InventoryAPI.slnx
dotnet build InventoryAPI.slnx --no-restore
dotnet test InventoryAPI.slnx --no-build --no-restore
./scripts/test-postgres.sh
```

O script usa `pg_isready` para verificar `127.0.0.1:5432` e executa apenas os testes da categoria `PostgreSQL`. A sessão que o executa precisa ter acesso à rede local. Com `INVENTORY_POSTGRES_TESTS=1`, o NUnit aplica as migrations uma vez antes da suíte em `inventory_test`. Configure `InventoryTest` e `InventoryTestMigrations` na mesma instância local. A execução comum de `dotnet test` dispensa essa etapa.

No PowerShell, execute o comando equivalente na raiz do repositório:

```powershell
$env:INVENTORY_POSTGRES_TESTS = '1'
dotnet test tests/Inventory.IntegrationTests/Inventory.IntegrationTests.csproj --filter 'TestCategory=PostgreSQL'
```

Com a API em execução, `GET /health` verifica o processo. `GET /health/ready` retorna 200 quando a conexão do runtime abre e 503 com ProblemDetails quando está ausente ou indisponível. Se a prontidão falhar, verifique porta, regras HBA, permissões do arquivo de senhas e existência do banco e papel. Para testar a sessão diretamente com prompt de senha:

```sh
"$pgbin/psql" -X -W -h 127.0.0.1 -d inventory_dev -U inventory_app -c 'SELECT 1;'
curl --fail --show-error https://localhost:7080/health/ready
```

Ao concluir a verificação, encerre somente o processo temporário iniciado neste procedimento.

```sh
"$pgbin/pg_ctl" -D "$pgdata" -m fast -w stop
```
