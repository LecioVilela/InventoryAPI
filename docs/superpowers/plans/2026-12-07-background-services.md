# Serviços de usuário no macOS

A API e o PostgreSQL serão supervisionados na sessão gráfica do usuário. A API usará releases versionadas com seleção atômica e configuração Development explícita. O PostgreSQL usará um plist fornecido ao Homebrew com opções de linha de comando sobre o cluster existente. A validação nesta etapa usa operações somente leitura no host e artefatos isolados.

## Implementação

- [x] Criar testes isolados para configuração de runtime, caminhos Unicode, limites de logs e reversão da seleção de releases. Confirmar que falham antes da implementação.
- [x] Criar `scripts/services/service.py`, supervisão e plists. Validar as rotas de comando, o diretório de trabalho absoluto, a assinatura do runtime e os modos de arquivo.
- [x] Publicar Release ARM64 fora do runtime ativo. Validar o manifesto antes da promoção e manter a release anterior recuperável. A API só muda de versão no próximo start ou restart.
- [x] Preparar a configuração PostgreSQL sem escrever em PGDATA. Validar os mesmos argumentos em modo `postgres -C` e exigir ausência do servidor e de listener na porta antes de chamar Homebrew.
- [x] Exigir confirmação explícita para alterações de host. Verificar a origem do plist, evitar sinais baseados em PID informado e documentar como recuperar o processo manual.
- [ ] Documentar ativação, credenciais, rotação, validação real em Development e Production e desinstalação. Executar testes isolados, build e regressão sem escrita no banco. Submeter a revisão independente.

Documentação, build, testes isolados, regressão unitária e revisão independente concluídos. Regressão de integração e aceitação no host pendentes pelas restrições de loopback e pela necessidade de autorização para ativar os serviços.

## Extensão de execução paralela

- [x] Exercitar a configuração de persistência sem abrir conexão. O perfil local aceita `inventory_dev` com seu runtime em `127.0.0.1:5432` e recusa `inventory_test`, preservando o destino de testes quando o perfil estiver ausente.
- [x] Manter o perfil nomeado `InventoryAPI` como ponto de configuração de portas do código-fonte. O F5 usa o mesmo perfil, com tarefa de build Debug e caminhos do workspace.
- [x] Verificar a publicação em diretório isolado, o destino do redirecionamento em TestServer e a independência dos arquivos de release após um build do código-fonte.
- [x] Atualizar README e guias, com teste simultâneo, depuração, ciclo de vida independente, critérios de compatibilidade de schema e confiança TLS por cliente.

Aceitação em Kestrel real, na sessão gráfica e nos clientes móveis pendente do ensaio no host.
