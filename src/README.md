# src/ — Projeto REAL

Esta pasta é o **aplicativo de produção** do Controller Mapper. A POC fechou o go/no-go
(ver [`../docs/POC_ROADMAP.md`](../docs/POC_ROADMAP.md)) e a stack foi decidida em
[`../docs/adr/0001-stack-de-implementacao.md`](../docs/adr/0001-stack-de-implementacao.md):

> **Engine C# / .NET 8 + UI = o protótipo HTML/CSS hospedado via WebView2, em processo único (tray).**

Hoje a pasta ainda está vazia: o próximo passo é fazer o scaffold dos projetos abaixo e migrar
o engine validado de [`../poc/`](../poc/) para `Core` / `Drivers`.

## Estrutura de projetos

```
src/
├─ ControllerMapper.Core/      # engine puro: perfis, remap, deadzones, layers, macros
│                              # SEM UI, SEM dependência de driver — testável headless
├─ ControllerMapper.Drivers/   # o que é Win32/driver-bound, atrás de interfaces:
│                              #   IVirtualPad (ViGEmBus hoje), HidHide, SendInput, leitura HID
├─ ControllerMapper.App/       # casca do app: tray + janela WebView2 frameless
│                              # serve a UI de assets/ui-proto/ e orquestra Core + Drivers
└─ ControllerMapper.Tests/     # testes do Core sem precisar de driver/controle físico
```

### Por que essa divisão

- **`Core` não conhece Windows.** Toda a lógica de mapeamento (o maior valor do produto) fica
  isolada de drivers e da UI, então dá pra testar o engine de forma headless e rápida.
- **`Drivers` isola o risco do ViGEmBus.** A saída de gamepad mora atrás da interface `IVirtualPad`;
  o ViGEmBus está arquivado e pode ser trocado por outro backend sem tocar no `Core`
  (ver [`../docs/ARCHITECTURE.md` §7.1](../docs/ARCHITECTURE.md#L164)).
- **`App` é só a casca.** Tray + engine + janela WebView2 vivem no **mesmo processo**; UI e engine
  conversam in-process (`PostWebMessage` / `WebMessageReceived`), sem IPC. A janela é *frameless* e
  reusa o protótipo HTML/CSS de [`../assets/ui-proto/`](../assets/ui-proto/) — inclusive a titlebar custom.

## POC vs. REAL

Tudo em [`../poc/`](../poc/) é validação que pode ser descartada sem dó e permanece como referência
e sandbox de experimentação. O produto **não herda atalhos** tomados durante a validação: o código
entra aqui reescrito sobre a estrutura acima.

Visão de arquitetura completa: [`../docs/ARCHITECTURE.md`](../docs/ARCHITECTURE.md).
Decisão de stack e alternativas rejeitadas: [`../docs/adr/0001-stack-de-implementacao.md`](../docs/adr/0001-stack-de-implementacao.md).
