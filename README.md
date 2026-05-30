# Controller Mapper

Aplicativo de desktop (Windows) para **remapeamento universal de controles**: roda em segundo plano,
detecta o jogo aberto e aplica automaticamente um perfil de mapeamento que o jogo enxerga como hardware real.

> **Fase atual: Prova de Conceito (POC).** O objetivo agora é só validar a viabilidade técnica.
> O plano completo de experimentos está em [`docs/POC_ROADMAP.md`](./docs/POC_ROADMAP.md).
> A visão de arquitetura do projeto **real** (pós-POC) está em [`docs/ARCHITECTURE.md`](./docs/ARCHITECTURE.md).

---

## Início rápido

### 1. Instalar os pré-requisitos de software

Abra o **PowerShell como Administrador** na raiz do projeto e rode:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1
```

O script instala/verifica, via `winget`:

- **.NET 8 SDK** (`Microsoft.DotNet.SDK.8`)
- **ViGEmBus** (`ViGEm.ViGEmBus`) — driver do controle virtual
- **HidHide** (`Nefarius.HidHide`) — driver para ocultar o controle físico

> **Reinicie o Windows** depois, se algum driver foi instalado agora — drivers de kernel costumam só ficar 100% ativos após um reboot.

### 2. Experimento 1 — leitura de controle ✅ concluído

Dois backends, porque os controles não falam a mesma língua:

```powershell
cd poc\ControllerMapper.Poc

# Backend HID/DInput  -> DS4 (nativo) e 8BitDo em modo D; decodifica sticks/gatilhos/botões
dotnet run

# Idem, porém SEM a deadzone do DS4 (mostra o drift bruto dos sticks)
dotnet run -- raw

# Backend XInput      -> 8BitDo em modo X e Xbox (estado normalizado, LT/RT independentes, botões nomeados)
dotnet run -- xinput
```

No modo HID, liste os dispositivos, escolha o índice e mexa nos controles. Para DS4 e 8BitDo o report já sai
decodificado (eixos/gatilhos/botões nomeados); o DS4 ainda **calibra o centro dos sticks** ao abrir. No modo
XInput, o primeiro controle conectado é lido direto. Toda sessão é gravada em `poc\ControllerMapper.Poc\logs\`.

> O **DS4 é HID nativo** (use o backend HID; gatilhos L2/R2 **independentes**). O **8BitDo em modo X** e controles
> Xbox usam o backend XInput. Para colocar o 8BitDo em modo X, normalmente segure **START + X** ao ligar.

**Resultado:** ✅ os dois backends leem os dois controles com latência instantânea. Layout dos reports e achados
em [`docs/POC_ROADMAP.md`](./docs/POC_ROADMAP.md).

### 3. Experimento 2 — controle virtual (ViGEmBus) ✅ concluído

Cria um **Xbox 360 virtual** e o move por código (sem controle físico), pra confirmar que o Windows o trata como
hardware real:

```powershell
cd poc\ControllerMapper.Poc
dotnet run -- virtual
```

Abra **Win+R → `joy.cpl`**: o "Controller (Xbox 360 For Windows)" aparece e reage sozinho. ✅ Confirmado.
**Pré-requisito:** ViGEmBus instalado via `setup.ps1` (e reboot, se o driver foi instalado agora).

### 4. Experimento 3 — ocultar o físico (HidHide) ✅ concluído

Abordagem **programática** (sem GUI): a POC configura o HidHide por código para esconder o controle físico de todos
os apps, menos dela mesma — eliminando o "input dobrado". Não precisa de admin pra rodar (só a instalação do driver
precisou).

```powershell
cd poc\ControllerMapper.Poc
dotnet run -- hide
```

Escolha o controle (o **DS4** é o caso limpo, HID puro). A POC se coloca na allowlist, oculta o controle e continua
lendo ele aqui — enquanto no **`joy.cpl`** ele deve ter **sumido**. Ao sair (Ctrl+C), o estado do HidHide é
**restaurado** automaticamente (o controle volta a aparecer).
**Pré-requisito:** HidHide instalado via `setup.ps1` (e reboot).

**Resultado:** ✅ testado em DS4 (HID via Bluetooth) e 8BitDo (modos D e X). Em todos os casos o controle some do
`joy.cpl` enquanto a POC continua lendo, e a config é restaurada ao sair. Detalhes (incluindo um bug do parser de
*instance ID* descoberto no DS4 via BT) em [`docs/POC_ROADMAP.md`](./docs/POC_ROADMAP.md).

> ⚠️ **Limitação conhecida:** o HidHide é filtro do *stack* HID. Apps que usam a API **XInput** (Steam, jogos
> modernos) continuam vendo controles em modo XInput **mesmo escondidos no HID**. Por isso o Exp. 4 (passthrough)
> vai usar **DS4 físico** (HID nativo, caso limpo) → Xbox 360 virtual.

### 5. Experimento 4 — passthrough ponta a ponta ✅ concluído

Encadeia os exps 1+2+3 num único binário: DS4 físico oculto → lido → traduzido → enviado pro Xbox 360 virtual.
**É o gate de viabilidade técnica do projeto.**

```powershell
cd poc\ControllerMapper.Poc
dotnet run -- passthrough     # alias: pt
```

Conecte o DS4, abra o `joy.cpl`, rode o comando. O `Wireless Controller` (DS4) some e dá lugar ao
`Controller (XBOX 360 For Windows)` — todo input do DS4 vai pro virtual em tempo real. Abra um jogo (ex.: Hero
Siege) e jogue normalmente; o jogo vê **apenas** o virtual, sem input dobrado. Ctrl+C restaura tudo.

**Resultado:** ✅ validado com DS4 (via Bluetooth) + Hero Siege. Mapping fixo 1:1 com tradução de eixos (deadzone
calibrada + Y invertido), gatilhos analógicos independentes, botões por posição (□→X, X→A, O→B, △→Y), D-pad
expandido. Detalhes do mapping em [`docs/POC_ROADMAP.md`](./docs/POC_ROADMAP.md).

> 📐 Latência **não foi medida** aqui (escopo do Exp. 8). Em teste subjetivo nada perceptível, e o caminho é
> arquiteturalmente favorável (leitura HID bloqueante, tradução em µs, ViGEmBus IOCTL rápido) — mas isso é
> raciocínio, não medida.

### 6. Experimento 5 — remapeamento via perfil JSON ✅ concluído

Mesmo pipeline do exp 4, mas o mapping deixa de ser hardcoded — vem de um arquivo JSON carregado no startup.
É a base do produto inteiro (sem isso é só passthrough sem propósito).

```powershell
cd poc\ControllerMapper.Poc
dotnet run -- remap                              # usa profiles/default.json
dotnet run -- remap profiles/swap-ab.json        # troca Cross<->Circle
dotnet run -- rm    profiles/invert-y.json       # inverte os eixos Y
```

Perfis-exemplo commitados em [`poc/ControllerMapper.Poc/profiles/`](./poc/ControllerMapper.Poc/profiles/).
O que não está no perfil cai pro mapping padrão (fall-through), então perfis curtos só listam as diferenças.
Schema completo (botões + transforms de eixo) em [`docs/POC_ROADMAP.md`](./docs/POC_ROADMAP.md).

**Resultado:** ✅ os três perfis validados no joy.cpl + `swap-ab.json` validado dentro do Hero Siege.

### 7. Experimento 6 — saída de teclado/mouse ✅ concluído

O mesmo perfil JSON agora também emite **teclas e cliques de mouse via `SendInput`** (Win32) — alternativa ao
gamepad virtual pra jogos mouse+teclado. Targets de botão ganham prefixos: `"key:Space"` dispara a tecla,
`"mouse:left"` o clique. Eixos podem desviar pra mouse (`{ "mouse": "x", "sensitivity": 3000 }`, em **px/seg**)
ou virar duas teclas digitais com threshold (`{ "keyNeg": "A", "keyPos": "D" }`, estilo WASD).

```powershell
cd poc\ControllerMapper.Poc
dotnet run -- remap profiles/kbm-demo.json   # Square=Space, R1=clique, RightStick=mouse
dotnet run -- remap profiles/kbm-wasd.json   # LeftStick=WASD, RightStick=mouse (FPS no controle)
```

**Resultado:** ✅ validado no Notepad + CS:GO (jogo com Raw Input). Stick→mouse funciona com sensibilidade alta
(3000 px/seg) — cada jogo escala input de mouse de jeito diferente, **tuning por jogo é esperado**.

> ⚠️ **Caveats descobertos** (corrigidos no código + documentados em `docs/POC_ROADMAP.md`):
> - **Steam Input agarra o DS4** mesmo com HidHide ativo — desligue "Compatibilidade com controles de PlayStation"
>   em Steam → Config → Controle → avançado.
> - **DS4 em Bluetooth troca o formato do report quando Steam/SDL toca nele** (`0x01` → `0x11`); a POC agora aceita
>   ambos via `TryNormalizeDs4`. Power-cycle do controle volta pro `0x01`.
> - **Mouse precisa de cadência fixa** (taxa de report do DS4 via BT é jittery) — o código emite movimento numa
>   thread dedicada a ~500Hz com `timeBeginPeriod(1)`.

### 8. Experimento 7 — detecção de jogo + troca automática de perfil ✅ concluído

O app agora roda em background e troca de perfil **sozinho** quando um jogo da lista abre/fecha — via WMI
(`__InstanceCreation/DeletionEvent` em `Win32_Process`, sem admin, latência ~1–2 s).

```powershell
cd poc\ControllerMapper.Poc
dotnet run -- auto                          # usa profile-map.json
dotnet run -- a profile-map.json            # alias
```

O `profile-map.json` mapeia `exe.exe → perfil.json`; um perfil **default** é obrigatório (cai pra ele quando nenhum
jogo da lista está rodando). Múltiplos jogos abertos formam uma **pilha LIFO**: o mais recente ganha, ao fechar
volta pro anterior. Edge detection das teclas continua válida no swap (mid-press solta a tecla antiga e dispara
a nova no tick seguinte).

**Resultado:** ✅ validado com Notepad + cs2.exe (Notepad como testbed barato — abre Notepad, perfil swap em
~1 s; abre cs2 por cima, swap pra kbm-wasd; fecha cs2, volta pra kbm-demo do Notepad; fecha Notepad, volta pra
default). Cleanup graceful em todos os cenários de erro (DS4 desconectado, perfil inexistente, Ctrl+C).

### 9. Experimento 8 — medição instrumentada de latência ✅ concluído

Instrumenta o hot path (`ApplyProfile + SubmitReport`) com `Stopwatch` (QPC, ~100 ns) e reporta avg/p50/p95/p99/max
periódicos + summary final com p99.9.

```powershell
cd poc\ControllerMapper.Poc
dotnet run -- bench                              # default.json (mínimo)
dotnet run -- bench profiles/kbm-wasd.json       # pior caso (mouse + WASD)
dotnet run -- b     profiles/kbm-demo.json       # alias
```

**Resultado:** ✅ avg **0.12–0.16 ms** em três perfis — **uma ordem de magnitude abaixo** do alvo de 2 ms do
roadmap. p99 < 1 ms; max < 17 ms (spike isolado de GC). Inter-report USB ~1.47 ms (~680 Hz, cadência máxima do
DS4). **Latência não é risco do produto.**

### 10. Experimento 9 — smoke test de anti-cheat ✅ concluído (informalmente)

Validação informal durante os exps 6/8 em **CS:GO** (VAC, user-mode) e **Arena Breakout** (ACE-style, kernel-mode) —
sem bloqueio ou aviso em nenhum dos dois. Cobre os dois tipos de AC em títulos competitivos. **Vanguard**
(TFT/Valorant) não foi testado deliberadamente — vira política de produto (lista de compatibilidade) se precisar.

---

## 🎯 POC FECHADA — viabilidade técnica provada

Todos os 9 experimentos do roadmap passaram. O gate de decisão (exps 1–4 verdes, 5/6 verdes, 8 sem lag, 7
funcional) foi atendido **com folga**. Detalhes em [`docs/POC_ROADMAP.md`](./docs/POC_ROADMAP.md).

**Próximo passo:** refatorar do POC para o produto real em `src/` — engine como biblioteca, UI tray, sistema
completo de perfis, instalador. **A stack está decidida** (ver [ADR 0001](./docs/adr/0001-stack-de-implementacao.md)):
engine C#/.NET 8 + UI WebView2 (protótipo HTML/CSS) em processo único. Estrutura dos projetos em
[`src/README.md`](./src/README.md). O código em `poc/` permanece como referência e como sandbox de
experimentação, não como base de produção.

---

## Estrutura do projeto

```
controller-mapper/
├─ ControllerMapper.sln     # solution (.NET) — referencia o projeto POC
├─ setup.ps1               # instala pré-requisitos (rode como Admin)
├─ README.md               # este arquivo
├─ .gitignore
├─ docs/
│  ├─ ARCHITECTURE.md       # arquitetura do projeto REAL (pós-POC)
│  └─ POC_ROADMAP.md        # roadmap da POC (experimentos + go/no-go)
├─ poc/                     # código de validação técnica (descartável)
│  └─ ControllerMapper.Poc/
│     ├─ ControllerMapper.Poc.csproj
│     ├─ Program.cs         # Exp. 1: leitura HID + XInput
│     ├─ VirtualPad.cs      # Exp. 2: controle Xbox 360 virtual (ViGEmBus)
│     ├─ HideExp.cs         # Exp. 3: ocultação programática (HidHide)
│     ├─ PassthroughExp.cs  # Exp. 4: passthrough ponta a ponta (DS4 oculto → X360 virtual)
│     ├─ Profile.cs         # Exp. 5+6: modelo + carregamento do perfil JSON
│     ├─ RemapExp.cs        # Exp. 5+6: engine data-driven (X360 + teclado/mouse)
│     ├─ WinInput.cs        # Exp. 6: P/Invoke SendInput + helpers de teclado/mouse
│     ├─ GameWatcher.cs     # Exp. 7: WMI watcher de processos
│     ├─ ProfileMap.cs      # Exp. 7: modelo + loader do profile-map.json
│     ├─ AutoExp.cs         # Exp. 7: entry point auto (watcher + hot-swap de perfil)
│     ├─ BenchExp.cs        # Exp. 8: medição instrumentada de overhead
│     ├─ profile-map.json   # Exp. 7: mapa exe → perfil
│     └─ profiles/          # Perfis-exemplo (default, swap-ab, invert-y, kbm-demo, kbm-wasd)
└─ src/                     # projeto REAL (reservado; ver src/README.md)
```

> **POC vs. REAL:** tudo em `poc/` é validação que pode ser descartada sem dó.
> O app de produção nasce em `src/` quando o go/no-go da POC fechar.

---

## Hardware e jogos de teste (já disponíveis)

- **Controles:** DualShock 4 (DS4) + 8BitDo
- **Jogo single-player (passthrough):** Hero Siege
- **Jogo com anti-cheat (Exp. 9):** Teamfight Tactics (TFT)

### Observações importantes

**8BitDo — modo de operação.** O 8BitDo aparece de formas diferentes no HID conforme o modo em que liga
(DInput, XInput, Switch, etc.). Para os testes, escolha um modo e seja consistente. Combinações comuns ao ligar:
`START + B` para DInput/genérico, `START + X` para XInput. Confira o manual do seu modelo. O **DS4 via cabo USB**
já aparece direto como HID.

**TFT usa Riot Vanguard.** O TFT roda sobre o cliente da Riot, que exige o **Vanguard** — um anti-cheat de
**modo kernel que carrega no boot** e é bastante rigoroso com outros drivers de kernel e com input virtual.
Por isso o Experimento 9 com TFT é um teste *duro* (e realista): a pergunta principal não é só "o mapeamento
funciona", mas "o Vanguard tolera o ViGEmBus/HidHide presentes no sistema". Como o TFT é jogado essencialmente
com **mouse/teclado**, o mapeamento relevante ali é controle → teclado/mouse (Experimento 6), não o gamepad virtual.
**Use uma conta descartável** e não se surpreenda se houver bloqueio — isso confirmaria a limitação já prevista na arquitetura.

---

## Stack (POC)

> A **stack de produção** (engine C#/.NET 8 + UI WebView2) está fechada no [ADR 0001](./docs/adr/0001-stack-de-implementacao.md),
> e a estrutura do app real em [`src/README.md`](./src/README.md). Esta seção descreve só a stack da POC.

C# / .NET 8 (`net8.0-windows`). Pacotes: `HidSharp` (leitura HID), `Nefarius.ViGEm.Client` (controle virtual) e `Nefarius.Drivers.HidHide` (ocultar o físico).
Se o `dotnet restore` reclamar de alguma versão fixada, rode `dotnet add package <nome>` para puxar a mais recente.

> A camada de saída de gamepad deve ficar atrás de uma interface, porque o ViGEmBus está arquivado e pode,
> no futuro, ser trocado por outro backend sem reescrever o resto.
