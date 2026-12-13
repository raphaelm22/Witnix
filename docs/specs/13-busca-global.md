---
title: Busca global (Ctrl+K)
status: in-progress
plan: docs/specs/plan.md#13
---

## Intent
Ctrl+K acha uma reunião por título, fala, nota ou tag.

## Code map
- Caixa e resultados de busca atuais no App e o que os alimenta (Host/Core) · `redesign/fatias-e-aceite.md` F11 · `redesign/prototipo.dc.html`

## Boundaries
- A busca procura conteúdo nas reuniões. O filtro da lista (lupa, item 16) é outra coisa: não misturar.
- A busca inteligente continua funcionando. Sem índice persistido novo. NativeAOT. Nada de testes pesados de GPU.

## Edge cases
| Caso | Esperado |
|---|---|
| Vários tipos de acerto | agrupados por reunião; título primeiro; termo destacado; pasta, data e duração |
| Acentos e maiúsculas | ignorados |
| Abrir uma fala | abre a gravação e vai até a fala, com destaque |
| "Só em <pasta atual>" | restringe à pasta e subpastas; não aparece sem pasta atual |
| Arquivo preso, corrompido ou ausente | os outros resultados aparecem |
| Digitação rápida / muitas gravações | UI não trava; resultado antigo não sobrescreve o novo |
| Janela de 960 px | a caixa de busca não corta o texto |

## Acceptance
- F11.1 a F11.4, nos dois temas, pt-BR e en.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`

## Implementation notes
- Já existia: Ctrl+K foca a caixa; Enter busca só falas (sem acento/caixa) e a busca inteligente; lista plana; abrir fala com destaque.
- Falas continuam no Host (contrato IPC e MCP inalterados); título, tags e notas são casados no App (`MainViewModel.Search.cs`).
- A busca literal roda ao digitar (250 ms); a inteligente só no Enter (cada consulta usa o Worker).
- `TranscriptSearch.Text`: até 3 falas por gravação, mais novas primeiro (antes, o teto de 200 podia esconder as recentes); JSON inválido não derruba a busca; aceita cancelamento.
- Arquivo preso ou corrompido: os demais aparecem e um aviso conta as gravações não lidas. O App relê os `transcript.json` para isso (o Host não informa): custo extra por busca, não medido em acervo grande.
- Busca inteligente: transcrição não lida não apaga mais o cache de embeddings (sem teste automatizado: exige o Worker com modelo).
- "Só em" usa a pasta da gravação aberta quando a busca começou.
- Placeholder passou a "Títulos, falas, notas e tags" (sem "(Ctrl+K)") e, com a caixa abaixo de 420 px, a busca inteligente vira só ícone. Barra lateral arrastada além do padrão em 960 px: não verificado.
