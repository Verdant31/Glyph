# Controller Mapper

Aplicativo de desktop (Windows) para **remapeamento universal de controles**. Roda em
segundo plano, detecta o jogo aberto e aplica automaticamente um perfil de mapeamento — o
jogo enxerga um controle Xbox padrão (ou teclado/mouse), sem saber que houve tradução no meio.

> Aplicativo completo e funcional. O código de produção vive em [`src/`](./src/); a pasta
> [`poc/`](./poc/) guarda, apenas como referência histórica, os experimentos que validaram a
> abordagem antes da implementação.

---

## O que ele faz

- **Remapeia botões, sticks e gatilhos** por perfil — incluindo trocas de botão, inversão de
  eixo, ajuste de deadzone e sensibilidade.
- **Saída flexível:** o controle físico vira um **Xbox 360 virtual** (para jogos que falam
  gamepad) ou emite **teclado e mouse** via `SendInput` (para jogos mouse+teclado).
- **Troca de perfil automática:** observa os processos abertos e ativa o perfil declarado para
  cada jogo; ao fechar, volta ao perfil anterior (pilha LIFO).
- **Sem input dobrado:** oculta o controle físico dos outros apps via HidHide enquanto o app
  segue lendo ele.
- **Roda na bandeja:** fechar a janela esconde para a bandeja e o remap continua ativo; só
  "Sair" encerra de fato. Instância única.
- **Editor visual:** mapa do controle interativo (clique no botão/stick para configurar),
  highlight ao vivo do input físico, e edição de perfis salva em disco.

## Como funciona

```
Controle físico ──► leitura (HID / XInput) ──► RemapEngine (perfil) ──┬─► Xbox 360 virtual (ViGEmBus)
        │                                                             └─► teclado/mouse (SendInput)
        └─ oculto dos outros apps via HidHide
```

- **`ControllerMapper.Core`** — engine puro de remapeamento (perfis, deadzones, transforms,
  troca automática). Sem dependência de driver ou UI, testável headless.
- **`ControllerMapper.Drivers`** — camada Win32/driver atrás de interfaces: leitura HID,
  ViGEmBus (controle virtual), HidHide (ocultar o físico), SendInput, watcher de processos (WMI).
- **`ControllerMapper.App`** — a casca: tray + janela WebView2 *frameless* que serve a UI
  HTML/CSS de [`assets/ui-proto/`](./assets/ui-proto/). UI e engine conversam in-process, sem IPC.

Detalhes de arquitetura em [`docs/ARCHITECTURE.md`](./docs/ARCHITECTURE.md) e a decisão de stack
em [`docs/adr/0001-stack-de-implementacao.md`](./docs/adr/0001-stack-de-implementacao.md).

## Controles suportados

- **DualShock 4 (DS4)** — via HID (USB ou Bluetooth); gatilhos L2/R2 analógicos independentes.
- **8BitDo** — nos modos DInput (HID) e XInput.
- **Controles Xbox** e compatíveis — via XInput.

Mais detalhes em [`docs/CONTROLLER_SUPPORT.md`](./docs/CONTROLLER_SUPPORT.md).

## Pré-requisitos

- **Windows 10/11 (x64)**
- **.NET 8 SDK**
- **ViGEmBus** — driver do controle virtual ([nefarius/ViGEmBus](https://github.com/nefarius/ViGEmBus))
- **HidHide** — driver para ocultar o controle físico ([nefarius/HidHide](https://github.com/nefarius/HidHide))

Para instalar tudo de uma vez, abra o **PowerShell como Administrador** na raiz do projeto e rode:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1
```

O script instala/verifica `.NET 8 SDK`, `ViGEmBus` e `HidHide` via `winget`.

> **Reinicie o Windows** se algum driver de kernel foi instalado agora — eles costumam só ficar
> 100% ativos após um reboot.

## Rodando o app

```powershell
dotnet run --project src/ControllerMapper.App -c Release
```

O app sobe na bandeja. Conecte o controle, escolha um perfil e clique em **Ativar**. Use o
editor para criar/ajustar perfis e declarar quais executáveis disparam a troca automática.

Para rodar os testes do engine (não precisam de driver nem de controle físico):

```powershell
dotnet test src/ControllerMapper.Tests
```

## Perfis

Perfis são arquivos JSON (botões + transforms de eixo + lista de `.exe` que ativam a auto-troca).
Os exemplos do app ficam em [`src/ControllerMapper.App/profiles/`](./src/ControllerMapper.App/profiles/):

- `default.json` — passthrough 1:1 (DS4 → Xbox).
- `swap-ab.json` — troca os botões de ação.
- `fps-wasd.json` — stick esquerdo → WASD, stick direito → mouse.
- `mira-suave.json` — sensibilidade/curva de mira ajustada.

O que não está no perfil cai no mapeamento padrão (fall-through), então perfis curtos só
listam as diferenças.

## Estrutura do projeto

```
controller-mapper/
├─ ControllerMapper.sln       # solution .NET
├─ setup.ps1                  # instala pré-requisitos (rodar como Admin)
├─ src/                       # app de produção
│  ├─ ControllerMapper.Core/      # engine puro (perfis, remap, auto-troca)
│  ├─ ControllerMapper.Drivers/   # HID, ViGEmBus, HidHide, SendInput, WMI
│  ├─ ControllerMapper.App/       # tray + janela WebView2 frameless
│  └─ ControllerMapper.Tests/     # testes do Core (headless)
├─ assets/                    # UI (HTML/CSS) e identidade visual
├─ docs/                      # arquitetura, ADRs, suporte a controles, roadmap
└─ poc/                       # código de validação técnica (referência/sandbox)
```

## Notas de desenvolvimento

A pasta [`poc/`](./poc/) contém os experimentos que provaram a viabilidade técnica (leitura de
controle, controle virtual, ocultação do físico, passthrough, perfis, saída de teclado/mouse,
troca por jogo, latência). É **referência e sandbox**, não código de produção — o app em `src/`
foi reescrito sobre essa base.

## Licença

[MIT](./LICENSE).
