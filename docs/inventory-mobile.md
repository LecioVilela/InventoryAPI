# Contrato observado no InventoryMobile

| Operação | Método e rota | Corpo e resultado esperados pelo cliente |
| --- | --- | --- |
| Login real | `PUT /api/users/login` | JSON com `Email` e `Password`. Um sucesso precisa conter `AccessToken` com essa capitalização para o desserializador atual. |
| Cadastro | `POST /api/users` | JSON com `UserId`, `Username`, `Email` e `Password`. O repositório verifica sucesso HTTP e dispensa corpo de resposta. |

A URL base atual é `https://products-api-luisdev.azurewebsites.net/api/`. Os repositórios usam Flurl 4 e seu serializador System.Text.Json. O cliente de login usa `JsonSerializer.Deserialize<LoginResponse>` sem opções web, portanto a capitalização de `AccessToken` tem efeito na compatibilidade de resposta.

O app usa MAUI 10 com Shell, ViewModels do CommunityToolkit e repositórios injetados. Em Debug, o login seleciona uma implementação simulada. Em Release, seleciona o repositório HTTP. O cadastro usa o repositório HTTP nas duas configurações. O ViewModel só verifica o token para navegar à Home e ainda precisa armazená-lo e enviá-lo como Bearer para consumir categorias. O cliente atual ainda não integra categorias. Consulte o [contrato e handoff de categorias](categories.md).

## Backends locais planejados

| Uso no mesmo Mac | URL base |
| --- | --- |
| Padrão local com serviço publicado | `https://localhost:7080/api/` |
| Depuração opcional com código-fonte | `https://localhost:7081/api/` |

A configuração atual do InventoryMobile permanece na URL indicada acima. Antes de trocar o destino na etapa de integração, verifique as duas portas com HTTPS e um cliente real. Os endpoints locais ficam em loopback e são destinados a clientes executados no mesmo Mac. Um iPhone físico usa seu próprio `localhost`. [Perfis do backend](background-services.md)

- **Mac Catalyst.** Use `localhost` e a confiança do macOS para o certificado efetivamente apresentado pelo Kestrel. Confira a instalação do certificado com `dotnet dev-certs https --check --trust` e teste `/health` em cada porta no Mac.
- **Simulador iOS.** O simulador usa a rede do Mac e pode acessar `localhost`. Confie explicitamente no certificado de desenvolvimento pertinente no simulador de teste, após a aprovação correspondente. Importe somente o certificado público. Confirme a confiança nas configurações do simulador se o iOS solicitar e abra `https://localhost:7080/health` e `https://localhost:7081/health` no Safari do simulador. Repita no aplicativo com a validação de nome e de cadeia de confiança ativa. Se usar um certificado diferente no Kestrel, valide a cadeia correspondente no cliente. [Acesso local em .NET MAUI](https://learn.microsoft.com/en-us/dotnet/maui/data-cloud/local-web-services?view=net-maui-10.0) · [Confiança no simulador iOS](https://developer.apple.com/videos/play/wwdc2020/10647/)

O backend implementa login e cadastro com os métodos e a capitalização acima. A integração do cliente com a API de categorias fica para uma etapa posterior.
