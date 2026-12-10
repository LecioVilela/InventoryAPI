# Autenticação

O InventoryMobile usa `POST /api/users` para cadastro e `PUT /api/users/login` para login. O cliente Release interpreta o campo `AccessToken` com capitalização exata. O login Debug simulado continua local ao app. Consulte o [contrato observado no cliente](inventory-mobile.md) antes de alterar a URL ou ativar o login real no modo Debug.

## Contrato HTTP

| Operação | Entrada | Respostas |
| --- | --- | --- |
| `POST /api/users` | `Username` obrigatório de 1–80 caracteres, somente letras A–Z (sem acentos, números ou símbolos) com um único espaço entre palavras e sem espaços nas pontas, `Email` válido de até 254, `Password` de 12–128 e `UserId` opcional | `204` para e-mail novo ou já registrado, `400` para entrada inválida (erro em `username` quando a regra falha) e `429` para limite excedido |
| `PUT /api/users/login` | `Email` válido de até 254 e `Password` de 1–128 caracteres | `200` com `{"AccessToken":"..."}`, `400` para entrada inválida, `401` para credenciais inválidas e `429` para limite excedido |
| `GET /api/users/me` | `Authorization: Bearer <token>` | `200` com `userId` e `userName` ou `401` para token ausente, inválido ou de usuário que não existe mais |

O binder aceita propriedades de entrada sem distinguir maiúsculas de minúsculas. A API gera o UUID, ignora o `UserId` enviado e normaliza o e-mail com `Trim` e maiúsculas invariantes. O nome é tratado como nome de exibição e pode se repetir. O índice único no e-mail normalizado protege registros concorrentes. Um cadastro repetido preserva o nome e a senha existentes. Ambas as requisições seguem o caminho de hash e escrita, mas diferenças de latência e outros canais ainda podem revelar a existência de uma conta.

Cadastro com caractere NUL no nome de usuário retorna `400` antes da persistência. O login responde com o mesmo ProblemDetails para usuário desconhecido ou senha incorreta. O PasswordHasher do ASP.NET Core Identity usa o formato Identity V3 com PBKDF2 e 210 mil iterações para hashes novos. Usuários desconhecidos também passam por verificação de senha contra um hash fictício. O login substitui hashes antigos quando o hasher solicita rehash, condicionando a atualização ao hash lido. Request bodies, senhas, hashes e tokens ficam fora das respostas de erro e do log de requisições.

Cadastro e login são anônimos e dividem o limite de 20 requisições por minuto por endereço de origem desta instância. Os controllers exigem autenticação por padrão e os endpoints de saúde são anônimos. Um token inválido recebe `401`. A autorização padrão do ASP.NET Core retorna `403` quando um principal autenticado falha em uma política. Nesta etapa todo usuário autenticado pode chamar `/api/users/me`.

## Configurar a chave local

Execute uma vez no terminal macOS na raiz do InventoryAPI. A chave aleatória passa por pipe até o Secret Manager. Mantenha esse valor em segredo e separado da configuração do banco.

```sh
(
  set -o pipefail
  openssl rand -base64 32 |
    jq -R '{ "Jwt:SigningKey": . }' |
    dotnet user-secrets set --project src/Inventory.API
)
```

O processo valida a chave antes de iniciar. O valor deve ser Base64 com pelo menos 32 bytes aleatórios. `Jwt:Issuer` e `Jwt:Audience` ficam definidos como `InventoryAPI` e `InventoryMobile` em `appsettings.json`. Use uma fonte segura de configuração para fornecer a chave fora de Development. User Secrets é local e grava texto simples com as permissões do perfil do usuário.

A API emite access tokens HS256 com validade de 15 minutos. A verificação exige assinatura HS256, correspondência exata de emissor e público, expiração e sujeito UUID, com tolerância de relógio de 30 segundos. O token contém apenas o identificador de usuário e informações de emissão e validade. Ao substituir a chave, os tokens assinados com a chave antiga deixam de ser aceitos.

## Migration de usuários

A migration `20261207185426_CreateUsers` cria `inventory.users`, a chave primária UUID e o índice único de e-mail normalizado. O histórico continua em `inventory_migrations`. Ela autoriza o runtime do banco de destino a usar `SELECT`, `INSERT` e `UPDATE (password_hash)` nessa tabela. O runtime continua sem permissão de DDL, de exclusão de contas e de acesso ao histórico. A migration é de avanço, e a reversão automática fica desabilitada para preservar dados de contas.

Depois do build, gere o SQL de revisão offline:

```sh
mkdir -p artifacts
ConnectionStrings__InventoryMigrations= dotnet ef migrations script 0 CreateUsers --idempotent --no-build \
  --project src/Inventory.Infrastructure --startup-project src/Inventory.API \
  --output artifacts/CreateUsers.sql
```

A opção `--inventory-test` seleciona `ConnectionStrings:InventoryTestMigrations` e exige `inventory_test` com seu papel de migrations. A opção padrão seleciona apenas `ConnectionStrings:InventoryMigrations` para `inventory_dev`.

```sh
dotnet ef database update 20261207185426_CreateUsers --no-build \
  --project src/Inventory.Infrastructure --startup-project src/Inventory.API -- --inventory-test
INVENTORY_POSTGRES_TESTS=1 dotnet test InventoryAPI.slnx --no-build --no-restore
```

Os testes relacionais fazem cadastro de contas sintéticas com identificadores exclusivos no banco isolado. O runtime de teste usa `InventoryTest`. O flag `INVENTORY_POSTGRES_TESTS=1` habilita os cenários PostgreSQL. Sem ele, esses cenários são ignorados pelo runner.

Somente **após revisão e aprovação explícita do destino `inventory_dev`**, aplique como `inventory_migrator`:

```sh
dotnet ef database update 20261207185426_CreateUsers --no-build \
  --project src/Inventory.Infrastructure --startup-project src/Inventory.API
```

A API não executa migrations no startup. Se a operação falhar, confira o destino, o papel e as entradas do histórico com a credencial de migrations antes de repetir. Erro de autenticação aponta para a configuração PostgreSQL, e erro de startup da chave JWT aponta para `Jwt:SigningKey`. [Configuração PostgreSQL](postgresql.md)

## Swagger UI e Scalar

Em Development, abra `/swagger` ou `/scalar/v1` em `https://localhost:7080` para testar o serviço publicado ou em `https://localhost:7081` para testar a instância interativa. As duas interfaces leem `/openapi/v1.json`, que publica o esquema HTTP Bearer e marca `GET /api/users/me` como protegido.

1. Cadastre uma conta de desenvolvimento com e-mail e senha sintéticos.
2. Use `PUT /api/users/login` e copie apenas o valor de `AccessToken`.
3. No Swagger UI, use **Authorize** do esquema **Bearer**. No Scalar, use a seção **Authentication** do esquema Bearer. Cole o token sem o prefixo `Bearer`.
4. Execute `GET /api/users/me`. O esperado é `200` com o identificador do usuário. Ao remover o token e repetir, espere `401`.

O acesso ao OpenAPI e às interfaces permanece restrito a Development. Requisições de autenticação devem usar a URL HTTPS da API.
