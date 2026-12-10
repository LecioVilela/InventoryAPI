# Categorias

Cada conta cria e consulta suas próprias categorias. A API obtém o dono do `sub` do JWT e gera um UUIDv7 para o identificador. A API lê do corpo somente os campos definidos para a operação. Enviar um dono, identificador ou estado adicional no cadastro não altera os valores definidos pela API.

O nome é obrigatório e aceita até 80 caracteres antes da remoção dos espaços nas extremidades. A resposta preserva a grafia do nome aparado. O PostgreSQL aplica unicidade por dono ao nome normalizado com maiúsculas invariantes. A regra vale para categorias ativas e inativas. Contas diferentes podem usar o mesmo nome.

Categorias nascem ativas. Uma categoria inativa continua disponível para seu dono e pode ser reativada. A listagem inclui ambos os estados por padrão. A API não oferece uma operação de exclusão.

## Contrato HTTP

Use o endereço local `https://localhost:7080/api/` e envie `Authorization: Bearer <accessToken>` em todas as requisições de categorias.

| Método e rota | Entrada | Sucesso | Erros específicos |
| --- | --- | --- | --- |
| `POST /api/categories` | `{"name":"Escritório"}` | `201` com a categoria, `Location` e `ETag` | `400` inválido, `409` nome já usado |
| `GET /api/categories` | `page`, `pageSize` e `isActive` opcionais | `200` com a página | `400` consulta inválida |
| `GET /api/categories/summary` | nenhum | `200` com `{"activeCount":0,"inactiveCount":0}` das categorias do usuário | `401` sem token |
| `GET /api/categories/{id}` | UUID | `200` com a categoria e `ETag` | `404` fora do escopo ou inexistente |
| `PUT /api/categories/{id}` | `{"name":"Material de escritório"}` e `If-Match` | `200` com a categoria e novo `ETag` | `400`, `404`, `409`, `412` versão antiga, `428` precondição ausente |
| `PATCH /api/categories/{id}/status` | `{"isActive":false}` e `If-Match` | `200` com a categoria e novo `ETag` | `400`, `404`, `412`, `428` |

Toda rota pode retornar `401` sem um token válido. O acesso a uma categoria de outro usuário retorna o mesmo `404` que um UUID inexistente. Erros usam `application/problem+json` com ProblemDetails. Erros de validação incluem `errors` por campo. Envie um único cabeçalho `If-Match` válido. Um cabeçalho presente e inválido recebe `400`. Se ele estiver ausente, a API responde `428` com `Cache-Control: no-store`.

```json
{
  "id": "018f0044-6677-7888-8999-aabbccddeeff",
  "name": "Escritório",
  "isActive": true
}
```

Em alterações, envie exatamente o `ETag` forte recebido no cabeçalho `If-Match`, incluindo as aspas. A API aceita uma única tag, sem curingas. A escrita exige correspondência de versão no PostgreSQL. Em `412`, consulte a versão atual e reconcilie a alteração antes de tentar novamente. Cada alteração aceita retorna uma nova tag.

### Listagem

`page` começa em 1 e vai até 10.000. `pageSize` aceita 1–100, com padrão 20. `isActive=true` retorna apenas as ativas e `isActive=false` apenas as inativas. A ordem é pelo nome normalizado e depois pelo UUID. Alterações entre consultas podem deslocar itens entre páginas, pois a paginação usa offset.

```json
{
  "items": [
    {
      "id": "018f0044-6677-7888-8999-aabbccddeeff",
      "name": "Escritório",
      "isActive": true
    }
  ],
  "page": 1,
  "pageSize": 20,
  "hasNextPage": false
}
```

Uma coleção vazia retorna `200` com `items: []`. Use `hasNextPage` para decidir se há outra página dentro do limite suportado. A página 10.000 sempre retorna `false` nesse campo. Para editar um item da lista, faça primeiro a consulta por UUID para obter a versão atual.

## Migration e teste relacional

A migration `20261207193704_CreateCategories` parte de `CreateUsers`. Ela cria `inventory.categories`, a chave estrangeira para `inventory.users` e o índice único composto de dono e nome normalizado. O papel de migrations de cada ambiente concede ao runtime correspondente leitura e inserção nas seis colunas atuais. A atualização se limita a `name`, `normalized_name`, `is_active` e `version`. O runtime permanece sem privilégios de exclusão, DDL, alteração de dono ou acesso ao histórico em `inventory_migrations`. A reversão automática está desabilitada para preservar as categorias.

Na raiz do projeto, compile e gere o SQL de avanço para revisar:

```sh
dotnet build InventoryAPI.slnx --no-restore
mkdir -p artifacts
ConnectionStrings__InventoryMigrations= dotnet ef migrations script CreateUsers CreateCategories \
  --idempotent --no-build --project src/Inventory.Infrastructure --startup-project src/Inventory.API \
  --output artifacts/CreateCategories.sql
```

Aplique e verifique primeiro em `inventory_test`, usando a configuração de migrations de teste já existente:

```sh
dotnet ef database update 20261207193704_CreateCategories --no-build \
  --project src/Inventory.Infrastructure --startup-project src/Inventory.API -- --inventory-test
dotnet ef migrations list --no-build --project src/Inventory.Infrastructure \
  --startup-project src/Inventory.API -- --inventory-test
INVENTORY_POSTGRES_TESTS=1 dotnet test InventoryAPI.slnx --no-build --no-restore
```

Os testes criam usuários e categorias sintéticos no banco isolado. A proteção do factory e dos papéis impede que esse fluxo de teste use `inventory_dev`.

Somente após aprovação explícita, aplique em `inventory_dev`, usando `inventory_migrator`:

```sh
dotnet ef database update 20261207193704_CreateCategories --no-build \
  --project src/Inventory.Infrastructure --startup-project src/Inventory.API
```

## Swagger, Scalar e InventoryMobile

Para testar o código-fonte em Development, inicie a API com `dotnet run --project src/Inventory.API --launch-profile InventoryAPI`. Abra `https://localhost:7081/swagger` ou `https://localhost:7081/scalar/v1`. Para exercitar o serviço publicado, use as mesmas rotas em 7080. Autentique com a conta sintética de desenvolvimento e use o esquema **Bearer**. Ambos os clientes leem `/openapi/v1.json`.

Crie uma categoria, siga o cabeçalho `Location` e copie o `ETag` para renomear ou mudar o estado. Verifique que repetir uma escrita com a tag anterior retorna `412`. Remova o token e confirme `401`. O [guia de autenticação](authentication.md) descreve como obter o token.

O InventoryMobile deve enviar Bearer a partir do `AccessToken` obtido no login real e ler os cabeçalhos `Location` e `ETag` além do JSON. O modo Debug simulado não fornece um JWT válido para a API. A URL atualmente observada no cliente ainda aponta para o backend anterior. Confirme o acesso a `https://localhost:7080/api/` e a confiança do certificado no Mac Catalyst e no Simulador iOS durante a integração.
