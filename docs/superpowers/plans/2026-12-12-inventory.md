# Inventory implementation plan

> For agentic workers use superpowers:subagent-driven-development or superpowers:executing-plans.

**Goal** Complete the inventory lifecycle across InventoryAPI and InventoryMobile.
**Architecture** Reuse owner isolation, versioned catalog entries and idempotent movements. Add shared workspaces with explicit membership. Preserve existing product and supplier contracts.
**Tech stack** .NET 10, EF Core 10, PostgreSQL, MAUI, NUnit.
**Spec** Full Inventory review accepted December 12, 2026, including optional improvements below.

## Global constraints

English UI and identifiers. No commits, cloud changes, destructive migrations or secrets. Upgrade with additive schema only. Maintain existing records. Test API and mobile separately.

## Review focus

- Manual or category blocks prevent downward adjustments.
- Partial receipt retries must never increment twice.
- Workspace access must not leak owner data.
- Physical counts conflict on intervening stock changes.
- Offline retries must preserve operation identity.

## Tasks

For each task write failing NUnit cases in tests, run the focused suite, implement the API and MAUI path, rerun tests and review the diff. Run ./scripts/test-postgres.sh for database changes.

- [ ] 1. Consolidate CatalogEntry.MoveStock, CatalogStore.ListAsync and SummarizeAsync, ModulePage, ModuleRepository, ModuleListState. Test manual Adjust, supplier search, filtered counts, write success with failed reload. Add signup, movement reasons and adjustments. Move page state into view models, cancel stale reads, align API errors and contracts.
- [ ] 2. UsersController, authorization and Shell. Add profile, password recovery and change, organizations, invitations, roles and audit. Test access matrix and owner isolation.
- [ ] 3. Catalog and stock. Add Supplies, consumption by department, SKU, barcode, units and fractional conversions, minimum, maximum, safety, lead time, prices and currency. Expand supplier contacts, terms, many-to-many sourcing, comparison, rating, delivery history. Test precision, distinct SKU and stock totals.
- [ ] 4. Purchasing. Suggestions grouped by supplier net of pending quantities, drafts, approvals, partial receipts, cancellation, freight, discounts, documents, PDF, history, weighted cost. Verify receipt replay and price snapshots.
- [ ] 5. Operations. Warehouses, bins, transfers, lots, expiry, FEFO, disposal, returns, losses, reservations and kits. Scanning, QR, label printing, physical counts, recount and approvals. Test transfer conservation and stale counts.
- [ ] 6. Home and reports. Quick actions, financial value, activity, purchases, consumption, expiring, stock, losses, turnover, ABC, inactivity and supplier performance. Filter by period, location, product, category and supplier. Excel/CSV import, PDF/Excel/CSV export. Verify totals and escaping.
- [ ] 7. Expansion. Photos, favorites, global search, notifications, offline queue, biometric unlock, localization, Android, demand forecasting. Test reconnection and platform permissions.
- [ ] 8. Validate dotnet test tests/Inventory.UnitTests, ./scripts/test-postgres.sh, local API health, dotnet test tests/InventoryMobile.Tests, Mac Catalyst, iOS and other available targets. Record gaps.

## Registro da validação local

A migração 20261212224721_InventoryOperations foi revisada e aplicada primeiro em inventory_test e depois em inventory_dev. As cinco migrações anteriores foram preservadas. Os privilégios adicionados se limitam às tabelas novas e aos dois papéis locais. O EF não detectou mudanças pendentes. Em outra instalação, revisar os privilégios com o administrador antes de publicar.

| Etapa | Resultado local | Limites e trabalho restante |
| --- | --- | --- |
| 1 | Ajuste, busca de fornecedores, totais filtrados, confirmação de gravação, motivos e cadastro implementados | Ainda há lógica de apresentação nas páginas e operações de persistência no controller. Não houve refatoração integral de MVVM e Application. |
| 2 | Equipe por proprietário, convite por e-mail cadastrado, aceite no app, revogação, perfil, senha, recuperação e auditoria | Um estoque compartilhado por proprietário. Sem envio de convites por e-mail. Códigos de recuperação dependem da chave de proteção do servidor. A troca de senha não encerra JWT já emitido antes do vencimento. |
| 3 | Produtos também podem ser insumos. SKU, código de barras, mínimo, máximo, unidade, prazo, custo, cotações e fornecedor preferencial | Unidades-base inteiras. Para usar 1,5 kg, cadastrar a unidade em g e converter com fator 1000. O preço é por unidade-base. Fotos e favoritos ficam no dispositivo. |
| 4 | Reposição por fornecedor e moeda, rascunho, aprovação, cancelamento, recebimento parcial, custo médio e documentos | Transições por linha. Anexos locais. A sugestão abate também rascunhos e considera a média de retiradas dos últimos 30 dias, sem sazonalidade. |
| 5 | Alocação por depósito, posição e lote, reservas, transferência, consumo, descarte, devoluções, kits e conferência de contagem | Contagem por item. Sem sessão coletiva por depósito. Separar o lote depois do recebimento. A lista prioriza vencimentos, sem baixa automática. QR disponível no menu de compartilhamento para impressão. |
| 6 | Indicadores mensais UTC, curva ABC sobre o valor atual, giro em 30 dias, filtros, relatórios e arquivos | Importação de até 500 produtos por arquivo com nome e mínimo. Os relatórios com múltiplas páginas não congelam o estoque durante a leitura. |
| 7 | Fila protegida para requisições sem confirmação na tela Stock, biometria na retomada Apple, lembrete local iOS, pesquisa e idiomas | Reenvio manual. Sem réplica offline do catálogo. Tradução parcial em pt-BR. Push remoto requer integração com provedor e credenciais. Android depende de aceite local das licenças pelo titular. |
| 8 | 41 testes unitários da API, 58 de integração sem PostgreSQL, 29 com PostgreSQL e 142 do app passaram. Compilações locais iOS Simulator e Mac Catalyst sem avisos. Login inspecionado no iPhone 17 simulado. API de desenvolvimento em 7081 pronta. | Pendente validar a interface autenticada em execução, câmera, impressão, biometria, notificações e arquivos em dispositivo. Windows não executado neste Mac. Sem implantação remota. |

Os endpoints adicionais estão em /api/operations. O cabeçalho X-Workspace identifica o proprietário selecionado e exige vínculo aceito. A ausência do cabeçalho seleciona o estoque pessoal. A documentação OpenAPI de desenvolvimento fica em /openapi/v1.json. Consultar também o roteiro em InventoryMobile/README.md.
