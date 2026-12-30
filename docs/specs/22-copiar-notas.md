---
title: Copiar notas formatadas
status: ready
plan: docs/specs/plan.md#22
---

## Intent
Um clique copia todas as notas, já formatadas e com cabeçalho, para colar no Teams, Outlook, Word ou num editor de Markdown.

## Requisitos
1. Botão **Copiar notas** na barra do painel de notas.
2. Cabeçalho: título da reunião, data e hora de início, duração e participantes.
3. Participantes: os nomes dos falantes da gravação. Falantes sem nome aparecem como contagem ("+ 2 não identificados").
4. A área de transferência leva duas versões: HTML (colar formatado) e Markdown (texto puro).
5. Confirmação curta: "Notas copiadas".

## Boundaries
- Só as notas; a transcrição continua em "Exportar como texto".
- Imagens (screenshots) ficam fora desta versão; o texto não mostra o link quebrado.
- Quem ficou calado na reunião não aparece: o app só conhece quem falou.

## Edge cases
| Caso | Esperado |
|---|---|
| Notas vazias | botão desabilitado |
| Sem transcrição ou sem nomes | cabeçalho sem a linha de participantes |
| Reunião pausada e continuada | data do primeiro início; duração do áudio |
| Tabelas, listas de tarefas, código | mantidos no HTML e no Markdown |

## Acceptance
- Colado no Teams e no Word, mantém títulos, listas, negrito e tabelas.
- Colado no Bloco de Notas, é Markdown legível.

## Verification
- Testes do gerador de HTML e Markdown.
- Colagem conferida à mão no app NativeAOT. No Windows o formato HTML da área de transferência exige um cabeçalho próprio: validar primeiro.
