# Revisão de arquitetura — 2026-12-19

| Campo | Valor |
|---|---|
| Commit analisado | `2e5085a` (`main`, igual a `origin/main`) |
| Comparado com | `docs/audit/BASELINE.md` (§0, atualizado após `27c7ad0`/`ce3d2c6`) e a revisão de arquitetura anterior (6 propostas implementadas em `20decd2`…`84aa295`: BuildRequest, ImageMount, ShellRules, ProgramIntake, BootContract, IBaseImageSource) |
| Commits desde então | `6672f1c` organizar ícones · `187674f` resolução de tela + IsoDisk · `5ccf6c0`/`d9fdd93` WOW64 · `f0c5eca` atualização cumulativa · `2e5085a` importar com subpastas |
| Executor | Claude Code (Opus 5.5), só leitura de código e comandos de medição; **nenhum código alterado** |
| Tickets existentes | `gh issue list --state all` = nenhum; nada foi duplicado. Os itens não repetem as 6 propostas anteriores (A2 estende o ImageMount, não o refaz) |

Vocabulário: módulo, interface, profundidade, seam, adapter, alavancagem (leverage), localidade (locality). Detalhe visual
dos itens ficou num relatório HTML fora do repositório (pasta temporária); este arquivo é o registro permanente.

## Métricas: baseline × agora

| Medida | Baseline §0 | Agora | Evidência |
|---|---|---|---|
| Testes | 359 | **408** | `dotnet test src/WinPEBuilder.sln` (0 falhas) |
| Build | 0 avisos | 0 avisos | `dotnet build` |
| Formatação | 0 achados | 0 achados | `dotnet format --verify-no-changes` exit 0 |
| CI | verde | verde | `gh run list`: `build` e `handoff-check` = success em `2e5085a` |
| Linhas novas em `src` | — | +4.256 / −1.469 em 45 arquivos | `git diff --stat ce3d2c6..HEAD -- src` |
| Módulo novo maior | — | `Core/Build/Wow64/` (5 arquivos, ~650 linhas + lista de 273) | |

O BASELINE §0 ainda diz 359 testes: está desatualizado (não é regressão; este arquivo registra o número atual).

## Itens

### A1 — REGRESSÃO: a limpeza de sobras não conhece as montagens nem os hives do WOW64 · **Forte**

> **Corrigido no mesmo dia** (ver o Log do `docs/STATUS.md`): `Wow64Installer.ReleaseHivesLeftoverAsync`/`ReleaseMountLeftoverAsync`
> chamados por `PrepareWorkDirectoryAsync`; testes `StaleWow64*` e `WithoutWow64Leftovers_NoRegistryCommandIsRun` em `BuildServiceTests`.

- **Evidência.** `WinPeBuildService.PrepareWorkDirectoryAsync` (`WinPeBuildService.cs:169`) só chama `run.Image.ReleaseLeftoverAsync()`, que cuida da pasta `work\mount`. O WOW64 cria uma **segunda** montagem em `work\wow64-src` (`Wow64Installer.cs:64-65`) e carrega dois hives de **nome fixo**, `HKLM\WPB_WOW_SRC` (arquivo `work\wow64-software.hive`) e `HKLM\WPB_WOW_DST` (o SOFTWARE de `work\mount`) (`Wow64Installer.cs:174-188`). O `ImageMount.HiveKeys` (`ImageMount.cs:144-151`) só acha hives cujo nome contém o caminho da pasta de montagem, então não acha nenhum dos dois.
- **Cenário.** O processo morre durante o WOW64, sem reiniciar o PC (fechado à força, travou, `taskkill`). Na geração seguinte, `/Cleanup-Mountpoints` não desmonta uma montagem válida, o `wow64-src` continua montado e o `.hive` continua carregado. `DeleteDirectory` falha e o usuário vê a mensagem "pasta presa". As regras 1 e 2 do BASELINE §8 ("liberar montagem esquecida antes de apagar"; "desmontar sempre") passam a valer só para uma das duas montagens.
- **Custo.** Pequeno, ~30 linhas: liberar também `work\wow64-src` com `ReleaseLeftoverAsync(cleanupMountpoints: false)`, parâmetro que já existe para isso, e descarregar os dois nomes fixos antes de apagar.
- **Risco.** Baixo. O `reg unload` é de nomes que só o app usa, e a falha continua segura (mensagem, nada apagado).
- **Proposta incremental.** (1) teste vermelho abaixo; (2) `PrepareWorkDirectoryAsync` libera as duas montagens e os hives conhecidos; (3) só depois pensar no A2.
- **Teste de proteção.** Em `BuildServiceTests`, com o `ScriptedRunner`: deixar `work\wow64-src` com conteúdo e `work\mount` vazio. Esperar, antes de apagar a pasta, `/Unmount-Image /MountDir:…wow64-src… /Discard`, depois `reg unload HKLM\WPB_WOW_SRC` e `reg unload HKLM\WPB_WOW_DST`. O teste atual de montagem esquecida (`work\mount`) continua passando.

### A2 — O "hive carregado" está espalhado em dois módulos · **Forte** (depois do A1)

- **Evidência.** Os dois módulos repetem `RegExe` (`ImageMount.cs:111`, `Wow64Installer.cs:17`). O descarregamento com nova tentativa e `GC.Collect` só existe no WOW64 (`Wow64Installer.cs:208-241`). O `ImageMount` tenta uma vez só (`ImageMount.cs:131`). Cada um sabe metade do problema: um conhece os hives nomeados pelo caminho, o outro os de nome fixo. O ramo `reg unload` do 0xC1420117 continua só com teste simulado (pendência do STATUS).
- **Custo.** Médio: um módulo pequeno ("hive da imagem": carregar, descarregar com novas tentativas, achar sobras por caminho **e** por nome conhecido), usado pelo `ImageMount` e pelo `Wow64Installer`.
- **Risco.** Médio, porque mexe no caminho do 0xC1420117, validado de verdade só uma vez. É preciso manter as mensagens e a ordem atuais.
- **Benefício.** Localidade: uma única regra de "como soltar um hive". Alavancagem: o próximo uso do registro offline (por exemplo, drivers e serviços) já nasce com limpeza de sobras.
- **Teste de proteção.** Todos os `ImageMountTests` atuais sem mudança, mais o teste do A1, mais um teste do módulo novo pela interface: "descarregar falha 2× e passa na 3ª" (runner simulado) e "acha sobras por nome fixo e por caminho".

### A3 — Informação da imagem lida em três lugares · **Vale explorar**

- **Evidência.** `DISM /Get-WimInfo` é executado e lido em `BaseImageSource.cs:172` (origem ISO) e em `Wow64Installer.ReadWimInfoAsync` (`:45-58`). A revisão do kernel (`MountedRevision`) mora em `Wow64Installer` (`:23-33`), mas a atualização cumulativa a usa a partir do serviço de build (`WinPeBuildService.cs:251`): uma etapa alcança o namespace de outra.
- **Custo.** Pequeno: juntar a leitura (`Get-WimInfo` mais a revisão montada) ao lado do `DismInfo`, que já é o parser.
- **Risco.** Baixo, é só mover código.
- **Teste de proteção.** Os testes atuais de `ParseWimVersion`/idioma continuam valendo. Novo teste: `MountedRevision` numa pasta com `Windows\System32\ntoskrnl.exe` copiado de um executável real devolve `FilePrivatePart`; sem o arquivo, devolve `null`.

### A4 — Cada opção nova do build se espalha por ~10 arquivos · **Vale explorar** (antes da injeção de drivers)

- **Evidência.** O WOW64 (`5ccf6c0`) e a atualização cumulativa (`f0c5eca`) tocaram o mesmo conjunto: `BuildOptions` (propriedade, `*Enabled`, validação; o `Validate` foi a 80 linhas e +41 só da atualização), `BuildRequest`, `UserSettings`, `WinPeBuildService.PlanSteps` mais a etapa em si, `MainWindow.xaml(.cs)` em 5 pontos (`ApplySettings :123-126`, `CollectSettings :147-148`, `ReadOptions :154-160`, habilitação `:298-305`, Procurar… `:511-525`) e 3 arquivos de teste. A ordem exigida pela Microsoft (pacotes → atualização → limpeza → … → commit → export) só está escrita no `PlanSteps`.
- **Custo.** Médio. O primeiro passo é só no Core: cada opção (WOW64, atualização) vira um módulo com validação e etapas, encaixado em pontos nomeados do plano. A tela fica como está.
- **Risco.** Médio, por causa da ordem das etapas. É protegido pelos testes de ordem existentes.
- **Benefício mensurável.** A próxima opção (drivers, já nas "Ideias futuras") passaria a tocar 1 módulo do Core mais a tela, em vez de 4 arquivos do Core. Com 3 adapters (WOW64, atualização, drivers), o seam é real, não hipotético.
- **Teste de proteção.** Os testes atuais `Update_IsAppliedAfterThePackages_CleanedUp_ThenTheBootWimIsCompacted`, `WithoutUpdate_NoUpdateCleanupOrExportStep`, de ordem do WOW64 e `Update_Validation_*` sem mudança, mais um teste que confere a lista de nomes de etapas para a combinação completa (pacotes + atualização + WOW64 + launcher + arquivos).

### A5 — "O que este WinPE executa" viaja como par de parâmetros · **Vale explorar**

- **Evidência.** `architecture` + `wow64` é passado separado para `ProgramCompatibility.Label/Warnings`, `ProgramWindow`, `DesignerWindow` e `FolderImportWindow` (`MainWindow.xaml.cs:353, 439, 449, 465, 491`). Só para passar o `wow64` adiante, o `5ccf6c0` precisou mexer nas três janelas e no `ProgramCompatibility`.
- **Custo.** Pequeno: um valor (arquitetura + WOW64) criado uma vez na `MainWindow`.
- **Risco.** Baixo.
- **Teste de proteção.** `Compatibility_X86OnX64_WarnsOnlyWithoutWow64` e os testes de `ProgramCompatibility`, reescritos pela nova interface com os mesmos valores esperados.

### A6 — Testes da atualização dependem do tamanho do TEMP da máquina · **Especulativo**

- **Evidência.** `BuildServiceTests.cs:28-29` encurtou a pasta temporária porque `BuildOptions.Validate` recusa pastas de trabalho com mais de 80 caracteres, medidos no caminho real. No CI, `C:\Users\runneradmin\AppData\Local\Temp\` + `wpb…` + `work` dá uns 60 caracteres, uma margem de ~20. Uma máquina com TEMP longo faz os testes da atualização falharem sem bug nenhum.
- **Custo.** Mínimo: o teste do limite usa um caminho artificial (a validação não exige que a pasta exista), e os testes de pipeline montam a pasta com o menor caminho possível, com uma asserção clara sobre a margem.
- **Risco.** Nenhum para o produto.
- **Teste de proteção.** Uma asserção de guarda no construtor do teste ("TEMP curto o suficiente"), que falha com uma mensagem explicativa em vez de um erro confuso de validação.

### A7 — "Sem resposta = reverter" está na janela, fora do módulo testado · **Especulativo**

- **Evidência.** O `ResolutionChanger` (`Launcher/Model/DisplayModes.cs`) é profundo e testado (9 testes, `IDisplayApi` falso). Já a regra de segurança "sem resposta em 15 s ou Esc = voltar" está no `ConfirmResolutionForm` e no `ResolutionForm.ConfirmOrRevert` (`ResolutionForm.cs:170-183`), sem teste.
- **Custo.** Pequeno: `ResolutionChanger` recebe "perguntar ao usuário" como função e decide reverter.
- **Risco.** Baixo.
- **Teste de proteção.** "Aplicou e o usuário não confirmou: chama `Revert(previous)`"; "confirmou: não reverte"; "reverter falhou: devolve o resultado para a mensagem".

## Desempenho

Não achei oportunidade com benefício mensurável. As etapas lentas são externas: o DISM, de 10 a 40 min com a atualização, e a cópia do WOW64. O código do app já lista em cache e compacta. A dupla varredura da pasta de arquivos (`CheckFilesFolder` e `CopyFilesAsync`) custa segundos diante de minutos do DISM, então não compensa mexer.

## Prioridade sugerida

1. **A1**: regressão real, barata, com teste claro.
2. **A2**: consolida o que o A1 tocar.
3. **A4**: se a injeção de drivers for a próxima funcionalidade, fazer antes dela.
4. A3, A5 (pequenos), A6 e A7 (oportunistas).

*Nenhum código foi alterado nesta revisão.*

## Execução (mesmo dia, a pedido do usuário: "faça todos A1–A7")

| Item | Commit | O que ficou | Testes |
|---|---|---|---|
| A1 | `59c6a8c` | `PrepareWorkDirectoryAsync` libera hives WPB_WOW_* → imagem principal → `wow64-src` | +3 (`StaleWow64*`, `WithoutWow64Leftovers…`) |
| A2 | `96a24eb` | `Core/Build/OfflineHive` (único dono do reg.exe) usado por `ImageMount` e `Wow64Installer` | +6 (`OfflineHiveTests`) |
| A3 | `d444e58` | `DismInfo.ReadAsync`/`WimInfo`/`MountedRevision`/`BuildNumber`; atualização não usa mais o namespace Wow64 | +2 |
| A4 | `f489244` | `IBuildFeature` + `BuildSlot`; `Wow64Feature`, `CumulativeUpdateFeature`; `BuildOptions.Validate` e `PlanSteps` sem regra de opção | +2 de ordem (escritos e verdes ANTES da mudança) |
| A5 | `771ef75` | `WinPeTarget` (arquitetura + WOW64); **bug corrigido**: a dica da tela principal avisava "não executam" para 32 bits com WOW64 ligado | +2 |
| A6 | `0b43f35` | validação com pasta fixa (borda 80/81), guarda com explicação nos testes que rodam a atualização, pasta padrão do app cabe no limite | +1 (e 1 reescrito) |
| A7 | (este commit) | `ResolutionChanger.ConfirmOrRevert` (sem "manter", Esc, tempo esgotado ou erro ao perguntar = voltar) e `ConfirmCountdown`; a janela só pergunta | +5 |

Total: 408 → 429 testes, 0 avisos, format limpo. Não verificado de verdade (exige admin/VM): interromper o app no meio do WOW64 e gerar de novo; a janela de confirmação de resolução no WinPE real depois da mudança.
