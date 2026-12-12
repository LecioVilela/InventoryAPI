# Prontidão do backend

## Verificação integrada

A solução tem seis projetos em `net10.0`. Domain permanece independente. Application concentra os casos de uso e contratos de persistência. Infrastructure implementa os repositórios com DbContext de escopo por requisição. A API reúne autenticação, autorização, validação HTTP e documentação. As leituras de categorias são projetadas e sem tracking. O filtro pelo dono vem do sujeito do JWT, acompanha as consultas e participa, com a versão esperada, da condição atômica de escrita.

A revisão desta etapa incluiu registro e login, saúde, as cinco operações de categorias, esquema Bearer, contratos JSON, cabeçalhos de concorrência e ProblemDetails. Um nome de usuário com NUL agora falha com 400 antes da persistência. Audiences JWT passam por comparação exata, incluindo a barra final. `If-Match` ausente continua retornando 428 com `Cache-Control: no-store`, enquanto um cabeçalho presente e inválido retorna 400. O OpenAPI descreve `isActive` como booleano obrigatório e nomes com comprimento mínimo de um caractere. A última página admitida não anuncia uma página fora do limite.

O build e o publish Release dependente do runtime foram executados. O EF confirmou o snapshot e listou `CreateUsers` e `CreateCategories` offline. O NUnit em processo executou 12 unitários e 33 integrações sobre TestServer, todos aprovados. O runner encontrou 10 casos adicionais com PostgreSQL, ignorados nessa execução. A execução anterior dos 10 unitários e 39 integrações, e a aplicação das duas migrations em ambos os bancos, foram informadas pelo usuário. A verificação offline desta etapa não consulta o histórico aplicado aos bancos.

O TestServer produziu o OpenAPI nativo, respondeu a Swagger e Scalar em Development e retornou 404 nessas rotas em Production. A sondagem verificou o redirecionamento HTTP, liveness e o 503 de readiness sem conexão configurada. Ela não exerce handshake TLS do Kestrel, navegador real ou PostgreSQL ativo.

## Limites de segurança e de operação

**Bloqueio para operação persistente.** O Mac da verificação tem SDK 10.0.403 e runtimes .NET e ASP.NET Core 10.0.14. Os boletins da Microsoft incluem os pacotes macOS arm64 dessa versão em faixas afetadas, com correções a partir de 10.0.15. Antes de operar o serviço, atualize o SDK/runtime pela distribuição aprovada do Mac e confirme os dois runtimes corrigidos no executável que será usado. A distribuição oficial do SDK 10.0.404 para Apple Silicon inclui 10.0.15. [Boletins ASP.NET Core](https://github.com/dotnet/announcements/issues/504) · [SDK para macOS](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

- A propriedade das categorias é autorizada na aplicação. Os papéis PostgreSQL separam runtime, migrations e ambientes. Essa separação não fornece isolamento entre donos a uma sessão SQL que já obteve a credencial de runtime.
- O rate limit de credenciais é local à instância e ao endereço de origem. O modelo atual não inclui confirmação de e-mail, revogação individual antes da expiração ou limitação compartilhada entre processos.
- `/health` mede o processo. `/health/ready` mede conectividade com PostgreSQL. Confirme as migrations aplicadas e os privilégios efetivos separadamente antes de usar readiness como sinal operacional.
- User Secrets e o Passfile dependem das permissões da conta local. Fora de Development, forneça `Jwt:SigningKey` e `ConnectionStrings:Inventory` por uma fonte segura de configuração. HTTPS depende do certificado disponível para o processo e confiável para o cliente. Preserve o listener em loopback e o redirecionamento ativo.
- O processo temporário PostgreSQL 18.7 foi observado em `127.0.0.1:5432`. Sua execução permanente depende da mudança de serviço autorizada na próxima etapa. Em launchd, defina executável e diretório de trabalho absolutos, ambiente explícito, obtenção segura de segredos, política de logs e verificação de desligamento. A API registra em stdout. O agente de usuário acompanha a sessão de login. [Guia Apple de agentes e daemons](https://developer.apple.com/library/archive/documentation/MacOSX/Conceptual/BPSystemStartup/Chapters/CreatingLaunchdJobs.html)

## Validação no terminal macOS

Após a atualização autorizada do SDK/runtime, execute na raiz do projeto:

```sh
dotnet --list-runtimes
dotnet package list --project InventoryAPI.slnx --vulnerable --include-transitive
dotnet build InventoryAPI.slnx --no-restore

dotnet ef migrations list --no-build --project src/Inventory.Infrastructure \
  --startup-project src/Inventory.API
dotnet ef migrations list --no-build --project src/Inventory.Infrastructure \
  --startup-project src/Inventory.API -- --inventory-test

INVENTORY_POSTGRES_TESTS=1 dotnet test InventoryAPI.slnx --no-build --no-restore \
  --logger 'trx;LogFilePrefix=readiness' --results-directory artifacts/test-results
```

Os dois comandos EF consultam o histórico e não aplicam migrations. Confirme que todas as migrations revisadas foram aplicadas nos dois bancos após a inicialização local e a execução da suíte PostgreSQL. Os testes relacionais escrevem somente dados sintéticos em `inventory_test`. A aceitação da suíte exige todos os testes unitários e de integração aprovados, com zero falhas e zero ignorados.

Para testar o artefato Release com as credenciais existentes de Development:

```sh
dotnet publish src/Inventory.API -c Release --no-restore --self-contained false \
  -o artifacts/readiness-publish
dotnet dev-certs https --check --trust
cd artifacts/readiness-publish
DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development dotnet Inventory.API.dll
```

Em outro terminal, verifique as rotas no Kestrel real:

```sh
curl -fsS https://localhost:7080/health
curl -fsS https://localhost:7080/health/ready
curl -sS -D - -o /dev/null http://localhost:5080/health
curl -fsS https://localhost:7080/openapi/v1.json | jq -e '.paths | length == 8'
open https://localhost:7080/swagger
open https://localhost:7080/scalar/v1
```

Espere 200 para os dois checks, 307 com destino HTTPS para o acesso HTTP e o carregamento do mesmo `/openapi/v1.json` nos dois navegadores. Siga os guias de [autenticação](authentication.md) e [categorias](categories.md) com dados sintéticos autorizados. Para um teste real em Production, pare o processo de Development, forneça as duas configurações sensíveis pela fonte aprovada e inicie do mesmo diretório com `DOTNET_ENVIRONMENT=Production ASPNETCORE_ENVIRONMENT=Production dotnet Inventory.API.dll`. Swagger, Scalar e OpenAPI devem retornar 404.

A etapa de serviços persistentes pode prosseguir após o runtime corrigido, a suíte completa com PostgreSQL e a verificação de Kestrel/HTTPS e dos navegadores. O [handoff mobile](inventory-mobile.md) registra a etapa posterior de mudança da URL e verificação de TLS nos dispositivos alvo.
