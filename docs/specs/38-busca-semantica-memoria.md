---
title: A busca por significado não carrega a biblioteca inteira na memória
status: review
plan: docs/specs/plan.md#38
baseline: 0d96ceb
---

## Intent
A cada busca por significado, o Host junta os vetores e os textos de todas as gravações numa lista só para devolver no máximo
20 resultados.

## Evidência (medição descartável sobre o baseline, 2026-12-24)
200 gravações de 600 trechos, com tudo já em cache: 215 MB presos ao mesmo tempo e 7 a 9 s, sem contar o Worker. O laço de
`SearchAsync` foi copiado para a medição.

## Code map
- `src/Witnix.Host/HostCore.cs:614-636` (lista `all`)
- `src/Witnix.Core/Search/TranscriptSearch.cs:115-120` (`Semantic`: filtra, ordena e corta em `SemanticTop`)
- `src/Witnix.Core/Search/TranscriptSearch.cs:134-170` (`EmbeddingCache`)

## Approach
1. Pontuar uma gravação por vez e guardar só os melhores resultados até ali. Os vetores da gravação são liberados em seguida.
2. Medir onde vão os segundos restantes (leitura do JSON, do `.npz`, hash). Se houver ganho simples, como ler em paralelo com limite,
   fazer aqui; um índice próprio fica fora.

## Boundaries
- Mesmos resultados, na mesma ordem, com o mesmo corte de pontuação.
- O cache continua sendo escrito só pelo Host e só quando algo mudou.
- Ler em paralelo não pode disputar o disco com uma gravação em curso.

## Edge cases
| Caso | Esperado |
|---|---|
| Empate na pontuação | mesma ordem de hoje |
| Menos de 20 resultados acima do corte | só eles |
| Gravação ilegível | é pulada, sem apagar o cache |
| Busca cancelada | para entre duas gravações |
| Biblioteca vazia | nenhum resultado |

## Acceptance
- Resultado igual ao atual num conjunto de teste com empates.
- Com o conjunto da evidência, a memória presa fica abaixo de 20 MB.
- O tempo não piora.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`

## Implementation notes
- `HostCore.RankAsync` pontua por gravação e guarda só os 20 melhores (`TranscriptSearch.Best`).
- Leitura de 4 em 4 (1 durante uma gravação). Medido com 200 x 600 trechos, só a leitura: 1,8 s em série, 0,47 s com 4.
- O teste de memória usa 30 x 500 trechos (limite de 10 MB); o conjunto inteiro da evidência não foi remedido.
