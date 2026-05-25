# src/ — Projeto REAL (reservado)

Esta pasta é reservada para o **aplicativo de produção** do Controller Mapper.
Hoje ela está vazia de propósito: estamos na fase de **POC**, e todo o código de
validação técnica vive em [`../poc/`](../poc/).

## Quando o código entra aqui

Assim que o POC fechar o "go/no-go" (ver [`../docs/POC_ROADMAP.md`](../docs/POC_ROADMAP.md)),
o app real começa a ser construído aqui, provavelmente dividido em projetos como:

- `ControllerMapper.Core` — lógica de mapeamento, perfis, detecção de jogo (sem UI).
- `ControllerMapper.App` — serviço em background / bandeja + UI de configuração.
- `ControllerMapper.Drivers` — abstração da saída de gamepad virtual (interface
  `IVirtualPad`) para não amarrar o projeto ao ViGEmBus (que está arquivado).

A separação POC vs. real é intencional: o POC pode ser jogado fora sem afetar o
produto, e o produto não herda atalhos tomados durante a validação.

Visão de arquitetura completa: [`../docs/ARCHITECTURE.md`](../docs/ARCHITECTURE.md).
