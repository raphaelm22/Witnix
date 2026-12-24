---
title: O Host distingue o app de uma ferramenta de IA
status: review
plan: docs/specs/plan.md#32
baseline: 0d96ceb
---

## Intent
O Host relança o app quando ele cai (ADR-01, ADR-03). Só que ele conta qualquer cliente como app, inclusive o servidor MCP
usado pelas ferramentas de IA. Disso saem dois erros:
1. Uma ferramenta de IA usa o Witnix e encerra: a janela do Witnix abre sozinha.
2. O app cai com uma ferramenta de IA conectada: ele não é relançado.

## Evidência (testes descartáveis sobre o baseline, 2026-12-24)
- Cliente que faz o mesmo que `Witnix.Mcp` (Hello e queda da conexão): `RelaunchUi` foi chamado 1 vez. O esperado é 0.
- App caindo com um cliente MCP conectado: `RelaunchUi` foi chamado 0 vezes. O esperado é 1.

## Code map
- `src/Witnix.Host/HostService.cs:31-38` (`HelloAsync` marca `isUi`) e o `Dispose` da mesma classe
- `src/Witnix.Host/HostCore.cs:1180-1200` (`UiConnected`, `UiDisconnected`)
- `src/Witnix.Contracts/HostApi.cs:14` (`HelloAsync`) e `Ipc.cs:14` (`ContractVersion`, hoje 22)
- `src/Witnix.App/HostConnection.cs:27` · `src/Witnix.Mcp/HostConnection.cs:65`

## Approach
1. `HelloAsync` recebe o tipo do cliente (`ClientKind`: `App` ou `Tool`). Só `App` conta em `UiConnected` e `UiDisconnected`.
2. A versão do contrato sobe.
3. Quem não informar o tipo é `Tool`: um cliente desconhecido nunca faz a janela abrir.

## Boundaries
- Nada muda no que a ferramenta de IA pode fazer.
- O limite de 3 relançamentos em 10 min continua.
- O parâmetro novo não pode transformar o erro de versão em "método não encontrado": um `Witnix.Mcp` antigo, ainda aberto pela
  ferramenta de IA depois de uma atualização, precisa receber `VersionMismatchException`, com a mensagem de hoje.

## Edge cases
| Caso | Esperado |
|---|---|
| MCP sai, app fechado na bandeja | nada abre |
| MCP inicia o Host sem o app | nada abre quando ele sai |
| App cai com um ou mais MCP conectados | app relançado |
| App sai por "Sair" | não é relançado |
| MCP da versão anterior conecta | erro de versão claro |
| Cliente cai antes do Hello | não conta |

## Acceptance
- Os dois casos da evidência viram testes e passam.
- Há teste de um Hello no formato antigo recebendo o erro de versão.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- À mão: com o app na bandeja, usar uma ferramenta de IA registrada e encerrá-la; depois encerrar `Witnix` pelo Gerenciador de
  Tarefas com a ferramenta aberta.

## Implementation notes
- `HelloAsync(int, ClientKind = Tool, CancellationToken)`. The default keeps the call of contract 22 and before (version only)
  reaching the version check; a test sends it over a real pipe and gets the version error. Item 33 can call the same Hello again:
  a second Hello on one connection counts the app once.
- The contract is 23. Item 30 and 29 add fields to `HostState` under the same number.
- `HostCore.RelaunchDelay` (internal) exists so the tests do not wait 2 s.
- Left to do by hand: with the app in the tray, use a registered AI tool and close it; then end `Witnix` in Task Manager with the
  tool open.
