# BASELINE — diagnóstico inicial do WinPE Builder

| Campo | Valor |
|---|---|
| Commit de referência | `cb480c145aaf9ea241a59af0dac5e0e462e947af` (HEAD de `main`, 2026-12-18) |
| Commit raiz do repositório | `aaa1549` (estrutura inicial do WinPE Test Lab); 33 commits no total |
| Data da auditoria | 2026-12-18 |
| Executor | Claude Code (Sonnet 5.5) |
| Branch / remote | `main`, igual a `origin/main` (sem "ahead/behind"); `origin` = `https://github.com/hawkinf/winpe-builder.git` (público; sem credenciais na URL) |
| Árvore de trabalho no início | limpa (`git status -sb` sem alterações); nada foi descartado |
| Alterações desta auditoria | **somente este arquivo** (`docs/audit/BASELINE.md`). Código-fonte, dependências, STATUS e infraestrutura intocados na auditoria em si; o retrato abaixo é anterior às correções descritas na seção 0. |

Legenda: **PASS** · **FAIL** · **BLOQUEADO** (não dá para executar aqui) · **N/A** (não se aplica / não configurado).
Tudo abaixo foi executado de verdade neste PC, exceto onde está escrito "leitura de código".
Esta sessão **não está elevada** (não é administrador), o que limita o que se pode exercitar (ver §9).

---

## 0. Atualização após a série de refatorações (2026-12-18, HEAD posterior ao `cb480c1`)

O restante deste documento é o retrato ORIGINAL (commit `cb480c1`) e foi mantido como registro. Situação atual dos itens:

| Item | Situação | Evidência |
|---|---|---|
| Build / publish | PASS | Release `--no-incremental` 0 avisos, 0 erros; publish single-file win-x64 com `launcher\` |
| Testes | PASS — **359** (eram 297) | `dotnet test src/WinPEBuilder.sln`; CI `build` (windows-latest) verde no GitHub |
| Cobertura (Core) | 90,7% linhas / 84,5% ramos (eram 88,0 / 82,3) | AdkLocator 34→93%, ProcessRunner 67→86%, AuthenticodeVerifier 93%, ImageMount 95%, ProgramIntake 100% |
| D1 comando de teste | RESOLVIDO | `AGENTS.md`/`CLAUDE.md` usam `dotnet test src/WinPEBuilder.sln` |
| D2 CI sem build/teste | RESOLVIDO | `.github/workflows/build.yml` (build Release + `dotnet format --verify-no-changes` + testes) |
| D3 formatação | RESOLVIDO | `.editorconfig`; `dotnet format --verify-no-changes` = 0 achados |
| D4 ARCHITECTURE.md modelo | RESOLVIDO | fluxos, dados/integrações e convenções preenchidos |
| D5 "WPF" no AGENTS.md | RESOLVIDO | stack corrigida |
| D6 sem `global.json` | RESOLVIDO | SDK 10.0.100, `rollForward: latestFeature` |
| D8 pacotes de teste | PARCIAL | Test.Sdk 18.13.0 e coverlet 10.1.1 atualizados; **xunit 2.9.3 mantido** (v3 exige o runner Microsoft.Testing.Platform no .NET 10 e troca de ~20 chamadas por `TestContext.Current.CancellationToken`; sem ganho funcional) |
| D9 `progs/` e `dist/` | RESOLVIDO | no `.gitignore` |
| S1 assinatura do instalador | RESOLVIDO | `AuthenticodeVerifier` usa WinVerifyTrust (hash + cadeia) e confere `O=` exato; testes com arquivo real da Microsoft e cópia adulterada |
| S2 `reg.exe` por PATH | RESOLVIDO | caminho completo em System32 (`ImageMount`); `powershell.exe`/`explorer.exe` seguem por nome (baixo risco) |
| S3 casamento do caminho do hive | ABERTO (baixo) | falha segura; sem mudança |
| D7 `LICENSE` | RESOLVIDO | licença MIT (copyright Hawk Informática), `LICENSE` na raiz e README atualizado |
| D11 / item 16 fluxo real elevado, QEMU, pendrive, ADK x86 | ABERTO | exige administrador / VM / hardware |
| Lixo de scripts PowerShell (PSScriptAnalyzer, 74 achados de baixa gravidade) | ABERTO | sem alteração |

Arquitetura: ver as 6 propostas implementadas no `docs/STATUS.md` (log de 2026-12-18): `BuildRequest`, `ImageMount`, `ShellRules`, `ProgramIntake`, `BootContract` e `IBaseImageSource`.

---

## 1. Resumo executivo

- Build, testes e publish: **PASS**. 0 avisos, 0 erros, 297/297 testes (Debug e Release).
- Nenhum pacote NuGet vulnerável; um pacote de teste (xunit 2.9.3) está marcado como legado.
- **FAIL**: `dotnet format --verify-no-changes` aponta 15 violações de espaço em branco (3 arquivos). Não há `.editorconfig` nem etapa de formatação no CI.
- **Lacunas principais**:
  1. O CI só roda `handoff-check`; **não compila nem testa** nada.
  2. Os 297 testes cobrem o Core (88,0% das linhas); o App WPF (~3,1 mil linhas) e a interface do Launcher (~2,6 mil linhas) **não têm teste automatizado**.
  3. Os fluxos que mexem no sistema (DISM, copype, `reg unload`, instalação do ADK, gravação em pendrive) **nunca foram executados de verdade em ambiente elevado** (já registrado no `docs/STATUS.md`).
- **Segurança (por leitura de código)**: a checagem de assinatura do instalador do ADK é mais fraca do que parece (§7, S1).
- A documentação do comando de teste (`dotnet test` na raiz) **não funciona** como escrita (§6, D1).

## 2. Stack, arquitetura e entry points

| Item | Achado |
|---|---|
| SDK | .NET SDK 10.0.302 em uso (10.0.110 também instalado); **não há `global.json`**, então vale o SDK mais novo da máquina |
| Solução | `src/WinPEBuilder.sln` com 4 projetos |
| `WinPEBuilder.Core` | `net10.0-windows`, lógica sem UI (Adk, Build, Processes, Programs). Sem pacote NuGet |
| `WinPEBuilder.App` | `net10.0-windows`, WPF, `WinExe`, entry point `App.xaml.cs` (`OnStartup`: confere elevação e reabre com `runas`); manifesto `requireAdministrator`; compila e embute o launcher em `launcher\`. Sem pacote NuGet |
| `WinPEBuilder.Launcher` | `net48`, WinForms, roda **dentro do WinPE** (shell). Sem pacote NuGet. Tem arquivos compartilhados por link com App/Core/Tests (`PeInfo`, `WallpaperGeometry`, `LauncherManifest`, `PeIconReader`) |
| `WinPEBuilder.Tests` | `net10.0-windows`, xUnit 2.9.3, Test.Sdk 17.14.1, runner 3.1.4, coverlet.collector 6.0.4 |
| Propriedades globais | `src/Directory.Build.props`: `TreatWarningsAsErrors=true`, `AnalysisLevel=latest` |
| Tamanho | Core 25 arquivos/3.365 linhas · App 11/3.151 (+8 XAML) · Launcher 12/2.602 · Tests 17/4.363 |
| Dependências externas de runtime | Windows ADK + WinPE add-on (copype, DISM, oscdimg); `reg.exe`; `explorer.exe` |
| Documentação | `README.md`, `AGENTS.md` (fonte única), `CLAUDE.md`/`GEMINI.md`/`.cursorrules`/`.github/copilot-instructions.md` (ponteiros), `docs/STATUS.md`, `docs/ARCHITECTURE.md`, `docs/agents/*`, `.claude/AGENT_RULES.md` |
| Resto do repositório | Também contém o "WinPE Test Lab" original (`scripts/uia-*.ps1`, `run.ps1`, `config/`, `tools/`) que coexiste com o app novo |

Regras lidas: `AGENTS.md`, `CLAUDE.md`, `.claude/AGENT_RULES.md`, `docs/STATUS.md`, `docs/ARCHITECTURE.md`, `.github/workflows/handoff-check.yml`, `.githooks/pre-commit`.
Hook de pré-commit **ativo** neste clone (`core.hooksPath = .githooks`).

## 3. Comandos oficiais encontrados

| Finalidade | Comando | Origem |
|---|---|---|
| Build | `dotnet build src/WinPEBuilder.sln` | AGENTS.md / CLAUDE.md |
| Testes | `dotnet test src/WinPEBuilder.sln` | STATUS.md (o `dotnet test` solto do AGENTS.md **falha**, ver D1) |
| Publish portátil | `run.ps1` ou `dotnet publish src/WinPEBuilder.App -c Release -r win-x64` | `run.ps1`, STATUS.md |
| Handoff | `pwsh scripts/check-handoff.ps1` | AGENTS.md |
| Análise estática | **N/A** como etapa separada: só os analisadores do compilador (`AnalysisLevel=latest` + `TreatWarningsAsErrors`) |
| Formatação | **N/A**: não há `.editorconfig` nem comando oficial; usei `dotnet format --verify-no-changes` só como medição |

## 4. Resultados das verificações

| # | Verificação | Comando | Resultado | Evidência |
|---|---|---|---|---|
| 1 | Build Debug | `dotnet build src/WinPEBuilder.sln -c Debug` | **PASS** | "Compilação com êxito. 0 Aviso(s), 0 Erro(s)" (4 projetos, incl. Launcher net48) |
| 2 | Build Release limpo | `dotnet build ... -c Release --no-incremental` | **PASS** | 0 avisos, 0 erros |
| 3 | Testes Debug | `dotnet test src/WinPEBuilder.sln -c Debug` | **PASS** | Com falha: 0, Aprovado: **297**, Ignorado: 0, Total: 297 |
| 4 | Testes Release | `dotnet test src/WinPEBuilder.sln -c Release` | **PASS** | 297/297 |
| 5 | Cobertura | `dotnet test src/WinPEBuilder.Tests --collect:"XPlat Code Coverage"` | **PASS** (medido) | Linhas 88,0% (1.957/2.223), ramos 82,3%; ver §5 |
| 6 | Formatação | `dotnet format src/WinPEBuilder.sln --verify-no-changes --no-restore` | **FAIL** | 15 erros `WHITESPACE`: `App/AssemblyInfo.cs` ×9, `App/DesignerWindow.xaml.cs` ×5 (linhas 154–155), `Core/Build/WinPeBuildService.cs` ×1 (linha 63: `var run =new BuildRun`) |
| 7 | Pacotes vulneráveis | `dotnet list ... package --vulnerable --include-transitive` | **PASS** | Nenhum pacote vulnerável nos 4 projetos (fonte: nuget.org, consulta online) |
| 8 | Pacotes preteridos | `... --deprecated` | **PASS com ressalva** | `xunit 2.9.3` marcado "Legacy" (alternativa `xunit.v3`); só no projeto de testes |
| 9 | Pacotes desatualizados | `... --outdated` | informativo | Tests: coverlet.collector 6.0.4→10.1.1, Test.Sdk 17.14.1→18.13.0, xunit.runner.visualstudio 3.1.4→4.0.2 (saltos de versão maior; não atualizei nada) |
| 10 | Publish single-file (só em pasta temporária, sem deploy) | `dotnet publish src/WinPEBuilder.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true` | **PASS** | `WinPEBuilder.exe` (123,6 MB) + `launcher\WinPELauncher.exe`; confirma que o conserto do IL3000 segue valendo |
| 11 | Publish x86 / framework-dependent | — | **NÃO EXECUTADO** | Não foi pedido; STATUS diz que foi testado antes (x86, self-contained), sem reconfirmação agora |
| 12 | Handoff | `pwsh scripts/check-handoff.ps1` | **PASS** | exit 0 (sem alterações de código pendentes) |
| 13 | CI no GitHub | `gh run list -L 5` | **PASS** | 5 últimas execuções de `handoff-check` = success, a mais recente em `cb480c1`. É o **único** workflow |
| 14 | PSScriptAnalyzer (scripts) | `Invoke-ScriptAnalyzer` em `scripts/` e `run.ps1` | **FAIL (baixa gravidade)** | 74 achados: 54 `PSAvoidUsingWriteHost`, 9 `PSAvoidUsingCmdletAliases`, 3 `PSAvoidUsingEmptyCatchBlock`, 3 `PSUseBOMForUnicodeEncodedFile`, 5 outros. Por arquivo: `run.ps1` 52, `check-handoff.ps1` 10, `uia-scan.ps1` 7, `uia-build.ps1` 3, `make-icon.ps1` 2 |
| 15 | Varredura de segredos/dados pessoais nos arquivos versionados | `grep` por padrões (api key, token, senha, chave privada, `ghp_`, `AKIA`, e-mail, caminho de usuário) | **PASS** (limitada) | Só ocorrências em texto de regras (AGENTS.md, copilot-instructions). É busca por padrão, **não** substitui scanner dedicado; o histórico do git não foi varrido |
| 16 | Fluxo real do app elevado (build de WinPE, DISM, ISO, pendrive) | — | **BLOQUEADO** | Exige administrador; esta sessão não é elevada. Também formata discos |
| 17 | Testes de integração / UI | — | **N/A** | Não existem; o que há são testes unitários do Core com `ScriptedRunner` (processos simulados) |

Efeito colateral das verificações: apenas `bin/` e `obj/` (ignorados pelo git). `git status -sb` continuou limpo; a saída do publish e do relatório de cobertura foi para a pasta temporária da sessão.

## 5. Testes e cobertura

- **297 testes** em 17 arquivos de teste; nenhum ignorado; nenhum `Skip`/`[Ignore]`; nenhum TODO/FIXME no código.
- Cobertura medida **só pelo assembly Core** (os arquivos do Launcher que são compilados no Core/Tests entram nele). O número inclui o arquivo gerado de regex (`RegexGenerator.g.cs`, 65%), então a taxa real do código escrito à mão é um pouco maior.
- Menores coberturas no Core (arquivos com ≥ 20 linhas):

| Arquivo | Linhas cobertas |
|---|---|
| `Core/Adk/AdkLocator.cs` | 34,1% (28/82) |
| `Core/Processes/ProcessRunner.cs` | 66,7% (84/126) |
| `Core/Adk/AdkInstaller.cs` | 68,0% (102/150) |
| `Core/Programs/ProgramScanner.cs` | 83,7% (82/98) |
| `Core/Build/UsbMediaWriter.cs` | 86,4% (76/88) |
| `Core/Build/WinPeBuildService.cs` | 89,4% (826/924) |

- **Sem nenhum teste automatizado**: `WinPEBuilder.App` (WPF: `MainWindow`, `DesignerWindow` com 46 KB, janelas) e a UI do `Launcher` (`DesktopForm`, `TaskbarForm`, `FolderForm`, `ProgramRunner`, `WinPeInit`, `Native`). A validação desses vem de testes manuais/QEMU descritos no STATUS.
- Cobertura não está configurada como meta nem exigida em CI (apenas o coletor está instalado).

## 6. Dívida técnica e pontos frágeis

| ID | Achado | Tipo |
|---|---|---|
| D1 | `AGENTS.md`/`CLAUDE.md` dizem `dotnet build src/WinPEBuilder.sln ; dotnet test`. O `dotnet test` solto, rodado na raiz, **falha** (`MSB1003`: sem solução/projeto na pasta). Deveria ser `dotnet test src/WinPEBuilder.sln` | Preexistente (doc) |
| D2 | CI não compila nem testa (só `handoff-check`, em `ubuntu-latest`; o projeto é Windows-only, então um job `windows-latest` com build+test seria necessário) | Preexistente |
| D3 | Sem `.editorconfig`/formatação padronizada; 15 violações de espaço em branco | Preexistente |
| D4 | `docs/ARCHITECTURE.md`: seções "Fluxos principais", "Dados e integrações" e "Convenções" ainda são o texto-modelo (`(descreva em 3–6 linhas…)`); só "Armadilhas conhecidas" está preenchida (e é longa) | Preexistente |
| D5 | `AGENTS.md` diz "C# .NET (WPF)", mas o Launcher é WinForms/.NET Framework 4.8 (de propósito, por causa do WinPE) | Preexistente (doc) |
| D6 | Sem `global.json`: o SDK usado muda conforme a máquina (hoje 10.0.302 e 10.0.110 coexistem) | Preexistente |
| D7 | Sem `LICENSE` na raiz (decisão do autor registrada no STATUS), mas o repositório é público | Preexistente (decisão) |
| D8 | `xunit` 2.x é "Legacy"; pacotes de teste com saltos de versão maior pendentes | Preexistente |
| D9 | Arquivos de terceiros no disco, fora do git: `build/` (árvore do PhoenixPE/PEBakery, vários MB), `progs/*.exe` (AIDA64, FurMark, Total Commander, WIMTools), `dist/x64/*.exe`. Estão protegidos só pelas regras `build/*`, `*.exe`, `*.dll`; **`progs/` e `dist/` não têm regra própria no `.gitignore`**, então um arquivo não-exe colocado ali seria versionado por acidente | Preexistente (risco baixo) |
| D10 | `docs/STATUS.md` cresce sem limite (≈ 85 linhas, entradas de log com parágrafos longos) | Preexistente |
| D11 | Fluxos de maior risco dependem de processos externos e privilégios (DISM/copype/oscdimg/`reg`/MakeWinPEMedia) e só têm teste com runner simulado | Preexistente (já em Pendências) |

## 7. Segurança (análise estática por leitura/busca; nada foi explorado)

| ID | Gravidade | Achado | Origem |
|---|---|---|---|
| S1 | **Média** | `AuthenticodeVerifier.IsSignedByMicrosoft` (`Core/Adk/AdkInstaller.cs:41-59`) usa `X509Certificate.CreateFromSignedFile`, que só **extrai o certificado do arquivo**; não valida se o conteúdo do instalador bate com a assinatura (o que exige `WinVerifyTrust`/`Get-AuthenticodeSignature`). Além disso aceita qualquer certificado cujo `Subject` *contenha* `O=Microsoft Corporation` e usa `X509Chain` com política padrão. Um instalador adulterado que preserve o bloco de assinatura original poderia passar. Mitigante: o download é por HTTPS de `go.microsoft.com` (fwlink). O instalador roda **elevado**. | Preexistente |
| S2 | Baixa | `reg.exe` e `explorer.exe` são chamados só pelo nome (resolução pelo PATH) num processo elevado. O DISM usa o caminho completo do kit. | `reg.exe`: **novo** (commit `9a4722d`, desta mesma sessão de trabalho); `explorer.exe`: preexistente |
| S3 | Baixa | `MountHiveKeys` compara o nome do hive com o caminho da pasta `mount` em texto; saída do `reg query` na codepage OEM pode não bater se o caminho tiver acentos (nome de usuário com acento). Falha segura: cai na mensagem amigável e **não apaga nada**. | **Novo** (`9a4722d`) |
| S4 | Baixa | `HttpClient` estático com timeout de 1 h (`MainWindow.xaml.cs:18`); sem verificação de hash do download além da assinatura (ver S1). | Preexistente |
| S5 | Informativo | Pontos positivos verificados no código/testes: a pasta de trabalho só é apagada dentro de `AppPaths.Root` (teste `WorkDirectoryOutsideAllowedRoot_IsRefused…`); cópia de pastas recusa Windows/System32/Program Files/perfil/raiz; `.winpe.json` é lido de forma estrita (máx. 5 MB, versão validada); gravação em pendrive só aceita disco removível e exige digitar a letra; `ProcessRunner` usa `UseShellExecute=false` e fecha o stdin; `CommandSpec.Quote` trata aspas e barras finais. | — |
| S6 | Informativo | Nenhuma dependência NuGet de runtime nos projetos de produção (só pacotes de teste), então a superfície de cadeia de suprimentos é mínima. | — |

## 8. Regras críticas — o que NÃO pode sofrer regressão

(Resumo das regras de `AGENTS.md`, `docs/ARCHITECTURE.md` e `docs/STATUS.md`; os testes que as guardam estão entre parênteses quando existem.)

1. **Segurança da pasta de trabalho**: nunca apagar fora de `AppPaths.Root`; nunca apagar por cima de uma imagem ainda montada (teste de recusa; teste da montagem esquecida).
2. **Desmontar sempre**: falha/cancelamento com imagem montada → `Unmount /Discard`; fechar a janela durante operação espera o desmonte.
3. **Elevação**: o DISM exige administrador; o app reabre elevado ou avisa (fluxo do UAC não é testado automaticamente).
4. **Pendrive**: só disco removível pronto, nunca o do Windows; confirmação digitando a letra; formata de verdade.
5. **Cópia de programas**: pastas protegidas recusadas; pasta de origem igual copiada uma vez só; limite de 1 GB no modo "dentro da imagem".
6. **Contrato Core → Launcher** (`programs.json` v1, campos opcionais `folder`, `layout`, `wallpaper`, `menuOrder`): launcher antigo/novo ignoram o que não conhecem; testes de paridade de pastas/subpastas/chaves de layout entre Core e launcher.
7. **Boot do WinPE**: `winpeshl.ini` com launcher + `cmd.exe` de reserva (evita loop de reinício); wpeinit em segundo plano; ícones lidos do PE à mão (o shell não funciona no WinPE).
8. **WinPE x64 não executa .exe de 32 bits**: aviso e confirmação antes de gerar (não bloqueia).
9. **ISO**: `oscdimg` com BIOS+UEFI (`-bootdata`), UDF; `copype` x64 e boot.wim de ISO x86.
10. **Configuração**: `settings.json` tolerante (nunca lança); `.winpe.json` estrito; qualquer campo novo em `UserSettings` exige atualizar `CollectSettings/ApplySettings` e o teste de ida e volta.
11. **Publish single-file**: launcher em `launcher\` com `ExcludeFromSingleFile`; reabertura elevada sem `Assembly.Location` (IL3000).
12. **Padrão de handoff**: STATUS atualizado no mesmo commit; push sempre para `origin/main`, sem `--force`; nada pessoal no repositório público.

## 9. Limitações desta auditoria

- Sessão **sem privilégio de administrador**: nenhum fluxo real com DISM/copype/`reg unload`/oscdimg/instalação do ADK/gravação em pendrive foi exercitado. Os resultados de "PASS" acima valem para build, testes unitários (processos simulados) e publish.
- Não foi executado boot de ISO em VM (QEMU) nesta auditoria; o que o STATUS afirma sobre o WinPE real vem dos registros anteriores, não foi reconfirmado.
- O consultor de vulnerabilidades do NuGet depende da fonte online (nuget.org) na data da consulta. Não há varredura de vulnerabilidades dos binários de terceiros em `progs/`/`build/` (fora do escopo e fora do git).
- Cobertura calculada a partir do relatório Cobertura (XML) por soma de linhas por arquivo; não houve análise de mutação.
- Análise de segurança é estática e parcial (busca de APIs sensíveis + leitura dos pontos S1–S4); não é um teste de intrusão.
- Histórico do git não foi varrido por segredos.

## 10. Preexistente × novo

- **Novos nesta janela de trabalho** (commits `9a4722d`, `cb480c1`; ambos já no GitHub): S2 (`reg.exe` por nome), S3 (fragilidade do casamento de caminho), e o fluxo de liberação de montagem esquecida que ainda **não foi validado de verdade, elevado** (coberto por 2 testes novos com runner simulado). Nada nesses commits causou falha de build/teste.
- **Todo o resto** (D1–D11, S1, S4) é preexistente.
- Não há regressão detectada em relação ao último estado documentado: o STATUS registrava 295 testes ok e agora há 297 (os 2 acrescentados em `9a4722d`).

## 11. Prioridades e próximos passos (sugestão; nada foi feito)

| Prio | Item | Risco se ignorado | Esforço |
|---|---|---|---|
| P1 | **Validar de verdade, elevado**: 1 geração x64 completa (ADK) e o caminho de montagem esquecida (reg unload). É a pendência mais antiga do STATUS | Bug só aparece no PC do usuário (como aconteceu com o erro 0xc1420117) | Médio |
| P1 | **S1**: trocar a checagem por validação real do Authenticode (`WinVerifyTrust` ou `Get-AuthenticodeSignature` via PowerShell) + conferir o emissor/cadeia, com teste | Instalador adulterado rodando elevado | Pequeno/médio |
| P2 | **D2**: workflow `windows-latest` com `dotnet build` + `dotnet test` (e `format --verify-no-changes` depois de resolver D3) | Regressão chega ao `main` sem aviso | Pequeno |
| P2 | **D1**: corrigir o comando de teste no `AGENTS.md`/`CLAUDE.md` | IA/pessoa roda o comando documentado e vê erro | Mínimo |
| P2 | **S2**: usar `Environment.SystemDirectory` para `reg.exe`/`explorer.exe` | Hijack por PATH (baixo) | Mínimo |
| P3 | **D3**: `.editorconfig` + aplicar `dotnet format` (15 pontos) num commit só de formatação | Ruído em diffs | Mínimo |
| P3 | Testes para a camada App/Launcher que dê para isolar (ex.: `ProgramRunner.Explain`, `WinPeInit`), e subir a cobertura de `AdkLocator` (34%) e `ProcessRunner` (67%) | Regressão silenciosa na UI e no localizador do ADK | Médio |
| P3 | **D4/D5/D6/D9**: preencher ARCHITECTURE.md, corrigir "WPF" no AGENTS.md, adicionar `global.json`, adicionar `progs/` e `dist/` ao `.gitignore` | Confusão de IAs novas; commit acidental | Pequeno |
| P4 | **D8**: migrar para xunit v3 / atualizar pacotes de teste (um de cada vez, com `dotnet test` entre eles) | Pacote legado | Pequeno/médio |
| P4 | Decidir sobre `LICENSE` (D7) | Reuso do código público sem termos claros | Decisão do dono |

---
*Relatório gerado sem alterar código (a seção 0 foi acrescentada depois das correções).*
