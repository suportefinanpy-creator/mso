# Relatório de auditoria — MSO - Múltiplos Serviços Organizacionais

**Data:** 16/12/2026  
**Parecer:** validado para os fluxos locais testados, agora também com PostgreSQL em Docker; **não aprovado nem certificado para produção**.

## Resumo executivo

A aplicação foi testada localmente com a API ASP.NET Core, primeiro em banco SQLite isolado e, nesta etapa, com PostgreSQL em Docker. Os fluxos exercitados de autenticação, agenda, clientes, isolamento entre empresas e exclusão de dados responderam conforme esperado. A migração local para PostgreSQL foi aplicada e os dados existentes foram copiados; a base SQLite original foi preservada. A correção para corpos inválidos e a ampliação da exportação de dados do titular foram compiladas e testadas.

Isso não equivale a uma auditoria de produção. O PostgreSQL e o teste de restauração foram locais, em container; uma instância gerenciada, implantação, monitoramento e recuperação de produção não foram validados. O projeto continua direcionado a `net8.0`, e há pendências de autenticação, configuração de origem, backup automatizado e cobrança. Portanto, **não declarar o MSO estável para produção neste momento**.

## Escopo e ambiente

- API em .NET 8, executada nesta máquina com o runtime .NET 11 e `DOTNET_ROLL_FORWARD=Major`.
- A bateria anterior de integração da API usou um banco SQLite descartável, separado do banco local de desenvolvimento; os artefatos temporários foram removidos ao final. A validação desta etapa usou PostgreSQL 16 em Docker.
- Frontend React/Vite compilado e inspecionado no navegador em preview de produção; validado também em viewport móvel de 390 px.
- O proxy local do frontend foi exercitado contra a API em `localhost:5000`.
- Não foi localizado projeto automatizado de testes .NET nem manifesto de dependências Python no workspace.
- O DNS de `www.mso.com.br` resolveu, mas a conexão HTTPS expirou neste ambiente de verificação; não foi possível confirmar resposta HTTP, certificado ou disponibilidade. Não houve acesso à infraestrutura de produção, PostgreSQL gerenciado, logs ou serviços externos do MSO.

## Alterações realizadas

- Substituído o ícone de template pelo favicon SVG do MSO; título, nome da aplicação, descrição, canonical, Open Graph e Twitter metadata foram configurados. A marca visível foi ajustada para **“MSO - Múltiplos Serviços Organizacionais”**.
- Adicionada validação explícita dos DTOs de autenticação, clientes, agenda e conta, com erros 400 em formato Problem Details. Exceções de corpo JSON inválido deixaram de expor a página de erro detalhada no ambiente de desenvolvimento.
- Inclusão de validação de datas e de cliente pertencente ao tenant tanto na criação quanto na atualização de compromissos.
- Exclusão de conta agora remove também os registros de auditoria associados à empresa.
- A exportação JSON passou a incluir perfil do titular e os eventos de auditoria vinculados a ele, além dos dados do negócio, clientes e compromissos; não exporta credenciais nem tokens.
- A configuração obrigatória do banco é verificada na inicialização; criado `/ready` para verificar conectividade com o banco, mantendo `/health` como verificação de processo.
- Arquivos relacionados: [frontend/index.html](frontend/index.html), [frontend/public/favicon.svg](frontend/public/favicon.svg), [frontend/src/App.tsx](frontend/src/App.tsx), [RequestValidationFilter.cs](api/Mso.Api/Endpoints/RequestValidationFilter.cs), [CrmEndpoints.cs](api/Mso.Api/Endpoints/CrmEndpoints.cs), [AccountEndpoints.cs](api/Mso.Api/Endpoints/AccountEndpoints.cs), [Program.cs](api/Mso.Api/Program.cs), [Health.http](api/Mso.Api/Health.http).

## Testes executados

| Área | Casos e resultado |
|---|---|
| Compilação | `dotnet build`: sucesso, 0 erros e 0 avisos. |
| Frontend | `npm run build` e `npm run lint`: sucesso. |
| Navegador | Título exato, canonical, Open Graph e referência do favicon conferidos; tela de cadastro visível; marca conferida em desktop e mobile; sem rolagem horizontal em 390 px. |
| Proxy local | Requisição de login com usuário sintético inexistente chegou à API pelo proxy e retornou 401, como esperado. |
| Autenticação | Cadastro válido 200; payload vazio, termos não aceitos e senha fraca 400; e-mail duplicado 409; senha incorreta 401; login válido 200. |
| Sessões e proteção de conta | Refresh token aceito uma vez (200) e reutilização rejeitada (401); cinco senhas incorretas resultaram em bloqueio temporário, com resposta 423 na tentativa seguinte. |
| Payloads inválidos | Corpo `null`, objeto vazio, nome/e-mail de cliente inválidos, título/datas inválidos e senha ausente foram rejeitados com 400. Os corpos JSON inválidos retornaram `application/problem+json` sem stack trace. |
| Clientes e agenda | Criação válida de cliente e compromisso 201; horário sobreposto 409; cliente inexistente 400; rotas protegidas sem autenticação 401. |
| Isolamento multiempresa | Tentativas de atualizar cliente ou compromisso de outro tenant retornaram 404; listas e dados permaneceram restritos ao tenant autenticado. |
| Conta e dados | Perfil consultado 200, nome inválido 400 e atualização válida 204; exportação 200; senha incorreta para exclusão 401; apagar dados e excluir conta 204. |
| Banco de teste | Após excluir as duas contas de teste, contagem final foi zero em `Clients`, `Appointments`, `AuditLogs`, `Users`, `Tenants` e `RefreshTokens`. |
| Readiness | SQLite local retornou 200 em `/health` e `/ready`. Em simulação local de `Production` sem `ConnectionStrings:Default`, o processo agora encerra na inicialização com mensagem explícita, em vez de responder saudável e falhar apenas durante as operações. |
| Dependências Node | `npm audit --omit=dev` não encontrou vulnerabilidades nas dependências de produção do frontend nem do serviço de IA. |
| Interface final | Recuperação de senha e os modais de Termos de Uso e Política de Privacidade foram validados no preview de produção local; em viewport móvel de 390 px, largura de página ficou igual à viewport e não houve rolagem horizontal. |

### Validação adicional após a migração para PostgreSQL

| Área | Casos e resultado |
|---|---|
| Compilação da API | `dotnet build --no-restore`: sucesso, 0 erros e 0 avisos após a correção de payloads inválidos. |
| PostgreSQL | `/health` e `/ready` responderam 200; migração EF Core aplicada ao PostgreSQL 16 local. |
| Payloads inválidos | Cadastro sem corpo, com `{}`, corpo `null` e JSON malformado responderam 400; os casos sem corpo e `{}` retornaram `application/problem+json`. |
| Fluxo autenticado | Cadastro e login 200; perfil 200; criação de cliente e compromisso 201; exportação 200; exclusão da conta sintética 204. |
| Integridade após teste | PostgreSQL permaneceu com 1 tenant, 1 usuário, 2 refresh tokens e 1 audit log migrados; 0 clientes e 0 compromissos. A conta sintética de teste foi excluída. |
| Origem da migração | O SQLite original permaneceu intacto com as contagens anteriores: 1 tenant, 1 usuário, 2 refresh tokens, 1 audit log, 0 clientes e 0 compromissos. |
| Exportação de dados | Conta sintética com cliente e compromisso foi exportada; perfil, negócio, os dois recursos e evento de auditoria foram incluídos, sem hashes de senha ou tokens; a conta foi removida após o teste. |
| Dependências .NET | `dotnet list package --vulnerable --include-transitive`: nenhum pacote vulnerável nas fontes configuradas. |

Os testes são verificações locais controladas. Não foram feitos testes de carga, penetração, desastre, restauração de backup de produção ou aceitação em produção.

## Achados e ações necessárias

### Validações e bloqueadores para produção

1. **PostgreSQL local validado; produção ainda não.** A migration inicial foi aplicada ao PostgreSQL 16 em Docker e os fluxos locais descritos acima passaram. `/ready` verifica conexão, não substitui validação de versão do schema, migração controlada, backup e restauração. O teste local de `pg_dump`/`pg_restore` passou; repetir a restauração a partir do backup automatizado em ambiente de homologação e na topologia de produção.
2. **Alerta transitivo do SQLite resolvido no projeto da API.** A configuração anterior incluía `Microsoft.EntityFrameworkCore.Sqlite` e o alerta para `SQLitePCLRaw.lib.e_sqlite3` 2.1.6. O provider SQLite foi removido do projeto da API na migração para PostgreSQL; a verificação atual com `dotnet list package --vulnerable --include-transitive` não encontrou pacotes vulneráveis. Repetir a verificação no pipeline e em todos os artefatos efetivamente publicados.
3. **Runtime de destino fora de suporte.** O projeto ainda aponta para `net8.0`; segundo a política verificada na auditoria anterior, o suporte ao .NET 8 terminou em 10/11/2026. A compilação local usou o runtime .NET 11 com roll-forward, o que não substitui uma atualização planejada. Migrar para uma versão suportada — preferencialmente .NET 10 LTS — e alinhar EF Core, Npgsql, runtime e pipeline de publicação.

### Riscos importantes antes de liberar o produto

4. **Provedores externos ainda não configurados.** Verificação de e-mail, recuperação de senha e MFA TOTP estão implementados no código. Faltam configurar o remetente/domínio Resend e a URL pública para entregar links reais; MFA TOTP exige o usuário cadastrar o segredo e validar o primeiro código em seu aplicativo autenticador.
5. **CORS ainda configurado para desenvolvimento.** `Cors:Origin` em [appsettings.json](api/Mso.Api/appsettings.json) está como `http://localhost:3000`. Definir o domínio/origem real e testar a topologia final (frontend e API na mesma origem ou separadas) antes da implantação.
6. **Backup manual restaurável; continuidade operacional pendente.** Um dump temporário em formato customizado foi restaurado em outro banco PostgreSQL local e as contagens conferiram; o banco temporário e o arquivo de teste foram removidos. Ainda não há evidência de backups agendados, cópia externa, criptografia, retenção, alertas ou restauração a partir da infraestrutura de produção.
7. **Planos e Mercado Pago parcialmente preparados.** A criação de preferência e o webhook estão implementados, mas não há credenciais reais nem validação com pagamento aprovado. Não apresentar Plus/Professional como assinaturas operacionais até configurar, testar cancelamento, renovação, reintegração e conciliação.
8. **Auditoria de segurança limitada.** A bateria exercitou validação e isolamento entre tenants, mas não foi pentest, teste de carga nem análise de phishing/malware em produção. Não afirmar “proteção avançada” com base somente nestes testes.

## SEO e publicação

As tags e o favicon foram verificados no build e no navegador. O canonical foi definido para `https://www.mso.com.br/`, endereço informado pelo proprietário. O DNS resolveu para o domínio, mas a conexão HTTPS expirou a partir deste ambiente; certificado, publicação, rastreamento e indexação por buscadores não foram confirmados. Metadados não garantem indexação ou posicionamento. Confirmar disponibilidade a partir de uma rede externa e, antes de divulgar, configurar sitemap, política `robots.txt` e cabeçalhos de segurança no host que servir o frontend.

## Checklist de prontidão para lançamento na internet

### Concluído e verificado localmente

- [x] API compila com 0 erros e 0 avisos.
- [x] Frontend compila, passa no lint e o preview de produção abre as telas de login e cadastro.
- [x] Serviço Node.js da IA compila com TypeScript.
- [x] PostgreSQL 16 está saudável no Docker local; a porta está vinculada somente a `127.0.0.1`.
- [x] Migration inicial foi aplicada; os totais do PostgreSQL conferem com os totais observados no SQLite de origem: 1 tenant, 1 usuário, 2 refresh tokens, 1 audit log, 0 clientes e 0 compromissos.
- [x] `/health` e `/ready` respondem HTTP 200 na API local.
- [x] Fluxos locais de cadastro, login, perfil, clientes, compromissos, exportação e exclusão passaram nos testes manuais já descritos.
- [x] Payload sem corpo, `null`, objeto vazio e JSON malformado são rejeitados com HTTP 400.
- [x] Cadastro exige confirmação de e-mail; reenvio e recuperação usam respostas neutras.
- [x] Tokens de verificação e redefinição são de uso único, expiram e são armazenados por hash.
- [x] MFA TOTP pode ser iniciado, confirmado e desativado pela conta.
- [x] Rascunhos de Termos e Política aparecem na interface com marcação clara de revisão jurídica.
- [x] Preferências Mercado Pago foram implementadas para os quatro períodos confirmados; falta configurar credenciais reais.
- [x] Preview de produção foi testado no navegador: recuperação de senha, Termos e Política de Privacidade renderizam corretamente.
- [x] `pg_dump` em formato customizado foi restaurado em uma base temporária isolada; as contagens restauradas coincidiram com a origem e os recursos temporários foram removidos.
- [x] `.env` local está listado no `.gitignore`; os valores secretos não foram lidos nem expostos durante esta avaliação.

### Pendente antes de um lançamento público

- [ ] **Confirmar o site público:** a tentativa HTTPS expirou nesta máquina. Verificar DNS, TLS/certificado, resposta HTTP e cabeçalhos de outra rede e corrigir o que for necessário.
- [ ] **Definir e preparar hospedagem de produção:** não foram encontrados Dockerfiles para API/frontend, configuração `appsettings.Production.json`, pipeline CI/CD ou manifests de deploy. O Compose existente é apenas para o PostgreSQL local.
- [ ] **Configurar a topologia real:** origem CORS de produção, URL pública da API/IA, proxy reverso, terminação TLS, encaminhamento de cabeçalhos, domínios e redirecionamento HTTPS.
- [ ] **Atualizar o runtime:** migrar de `net8.0` para uma versão suportada e repetir build, testes e análise de dependências.
- [ ] **Provisionar banco gerenciado:** credenciais em gestor de segredos, acesso de rede restrito, migrações controladas e plano de capacidade.
- [ ] **Automatizar continuidade:** backups cifrados e agendados, cópia fora do servidor, retenção/expurgo, alertas de falha e exercício de restauração na infraestrutura escolhida.
- [ ] **Completar credenciais e entrega real da autenticação:** Resend precisa de chave, domínio/remetente e URL pública; TOTP está funcional, mas o fluxo real ainda exige e-mail configurado.
- [ ] **Configurar IA em produção, se fizer parte do lançamento:** definir `MSO_API_URL`, `JWT_KEY` e `ANTHROPIC_API_KEY` no gestor de segredos e validar chamadas reais. Não há `.env` local do serviço de IA, e seu build TypeScript não comprova integração com o provedor.
- [ ] **Fechar privacidade/LGPD:** revisar Termos/Política, base legal, retenção e exclusão com orientação jurídica. A exportação agora inclui perfil do titular, negócio, clientes, compromissos e eventos de auditoria do próprio titular; validar formalmente se o conteúdo, formato e processo atendem às obrigações aplicáveis.
- [ ] **Finalizar comercialização Plus/Professional:** configurar credenciais Mercado Pago e webhook, validar pagamento aprovado, cancelamento, renovação, reconciliação e comunicação ao usuário antes de vender.
- [ ] **Adicionar validação automatizada de release:** não foi localizado projeto .NET de testes, suíte E2E ou pipeline. Criar testes automatizados de API e frontend e executá-los em CI/homologação; acrescentar testes de carga e recuperação conforme o risco.
- [ ] **Preparar operação:** logs centralizados sem segredos/dados excessivos, métricas e alertas, monitoramento de disponibilidade, resposta a incidentes e procedimento de rollback.

### Estimativa de prontidão

**Estimativa técnica atual: 58/100 (aproximadamente 58%). Recomendação: não liberar cadastro público nem operação comercial ainda.** É uma estimativa ponderada desta avaliação, não uma certificação:

| Dimensão | Pontos |
|---|---:|
| Funcionalidade e interface local | 17/20 |
| API, persistência e migração de dados | 17/20 |
| Infraestrutura e publicação | 2/20 |
| Segurança e privacidade | 12/20 |
| Backup e continuidade operacional | 4/10 |
| Testes e evidências de release | 6/10 |
| **Total** | **58/100** |

O percentual reflete prontidão para lançamento público, não o percentual de código implementado. A ausência de infraestrutura de produção validada, configuração de domínio/API e backups operacionais é suficiente para bloquear o lançamento, mesmo com os fluxos locais passando.

## Conclusão

**Saúde local: satisfatória para continuar desenvolvimento e homologação nos fluxos cobertos, incluindo persistência PostgreSQL, migração de dados, restauração local de backup, exportação ampliada, verificação de e-mail, recuperação de senha, MFA TOTP e interfaces de cobrança. Prontidão estimada para lançamento: 58%. Saúde de produção: não certificada; lançamento público não recomendado até configurar provedores reais, resolver os bloqueadores do checklist e validar o domínio e a infraestrutura real.** Não usar este relatório como declaração de aprovação de produção.
