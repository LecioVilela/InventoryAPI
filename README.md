# InventoryAPI

Backend ASP.NET Core 10 para o InventoryMobile. A API inclui persistência PostgreSQL com EF Core, autenticação Bearer, categorias privadas por usuário e documentação interativa em Development.

## Quick Start

Use um terminal macOS com acesso ao NuGet e o SDK .NET 10. Na raiz do projeto:

```sh
dotnet dev-certs https --check --trust
dotnet restore InventoryAPI.slnx
dotnet run --project src/Inventory.API --launch-profile InventoryAPI
```

Configure as [conexões locais do PostgreSQL](docs/postgresql.md) antes da primeira execução. O perfil InventoryAPI aplica as migrations revisadas em `inventory_dev` ao iniciar pelo terminal ou F5.

Configure a chave JWT uma vez conforme o [guia de autenticação](docs/authentication.md) antes de iniciar a API. Se a primeira verificação falhar por falta de certificado, execute `dotnet dev-certs https --trust` na sessão gráfica e aceite o diálogo do macOS. Em outro terminal, abra a documentação interativa com `open https://localhost:7081/swagger`.

## Endereços padrão

| Perfil | HTTP | HTTPS |
| --- | --- | --- |
| Serviço publicado | `http://localhost:5080` | `https://localhost:7080` |
| Desenvolvimento e depuração | `http://localhost:5081` | `https://localhost:7081` |
| PostgreSQL compartilhado | `127.0.0.1:5432` (TCP) | |

Use `/api/`, `/health` e `/health/ready` no HTTPS de cada perfil. Em Development, `/swagger`, `/scalar/v1` e `/openapi/v1.json` estão disponíveis nas duas portas. O backend local padrão planejado para o InventoryMobile é `https://localhost:7080/api/`, com `https://localhost:7081/api/` para depuração opcional.

## Depuração com VS Code

Use a extensão oficial **C#** (`ms-dotnettools.csharp`) com o SDK .NET 10 no PATH. **C# Dev Kit** (`ms-dotnettools.csdevkit`) é opcional para gerenciamento da solução. Abra a raiz com `code .`, selecione **InventoryAPI (Development)** em **Run and Debug** e pressione **F5**. A tarefa compila o projeto em Debug e carrega o perfil nomeado `InventoryAPI`. Defina breakpoints no código da API e use `https://localhost:7081` para disparar as requisições. [Configuração do depurador C#](https://code.visualstudio.com/docs/csharp/debugger-settings)

## Configuração e validação

Os endereços publicados vêm de `Kestrel:Endpoints` em `src/Inventory.API/appsettings.json`. O perfil interativo substitui esses endereços por meio das variáveis do próprio processo em `launchSettings.json`. O redirecionamento usa a porta HTTPS efetiva em cada instância. O build Debug grava em `bin/Debug` e a implantação permanece em releases versionadas fora do repositório. As duas instâncias compartilham `inventory_dev`. Coordene mudanças incompatíveis de schema antes de executar versões diferentes em paralelo. [Compatibilidade de banco e operação simultânea](docs/background-services.md)

```sh
dotnet build InventoryAPI.slnx --no-restore
dotnet test InventoryAPI.slnx --no-build
curl --fail --show-error https://localhost:7081/health
```

A solução tem o domínio independente, a camada Application para casos de uso e interfaces, Infrastructure para adaptadores e API para composição e transporte HTTP. A suíte de integração usa WebApplicationFactory para verificar rotas e o documento OpenAPI em memória. Os testes de integração HTTP em memória não verificam o certificado do Kestrel nem interações no navegador.

Consulte o [guia do PostgreSQL](docs/postgresql.md) para configurar os papéis, o armazenamento das credenciais, as migrations e os testes isolados. Veja o [contrato atual do cliente móvel](docs/inventory-mobile.md) antes de alterar a integração.

Consulte o [contrato de categorias](docs/categories.md) para a integração do cliente, paginação e alterações com ETag.

Veja a [verificação integrada e as condições para serviços persistentes](docs/backend-readiness.md).

Para operação local com LaunchAgents, veja o [guia de serviços em segundo plano no macOS](docs/background-services.md).
