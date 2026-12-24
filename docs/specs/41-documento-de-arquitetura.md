---
title: O documento de arquitetura descreve o Witnix de hoje
status: review
plan: docs/specs/plan.md#41
baseline: 0d96ceb
---

## Intent
`docs/arquitetura/README.md` é de 2026-10-23 e ainda diz "Em validação". Desde então entraram o MCP, o macOS, as pastas, os prompts e
várias versões públicas. Quem chega ao projeto por ele recebe um desenho errado.

## O que está errado ou falta
| Onde | Hoje diz | O que é |
|---|---|---|
| Cabeçalho | versão 1, "Em validação" | aplicativo publicado |
| Resumo e contêineres | três processos | há também o `Witnix.Mcp`, iniciado pelas ferramentas de IA, que lê as pastas e fala com o Host |
| Escopo | fora da v1: gravação automática, escolha do modelo Whisper, NVIDIA e macOS | os quatro existem |
| Estrutura da solution | sem `Mcp` nem `Platform.Mac` | incluir os dois |
| Estrutura da solution | "Só o Host conhece o Windows" | o app também referencia `Platform.*` (player, captura de tela, início com o sistema) |
| ADR-04 | o Host é o único que escreve na pasta da gravação | o app grava as capturas de tela direto (`Screenshots.cs:14-24`, `MainViewModel.cs:939`) |
| ADR-05 e seção 6 | duas regras diferentes para a transcrição ao vivo quando o Worker cai | vale a do ADR-05, depois do item 37 |
| Falta | — | pastas virtuais (`folders.json`), Lixeira, prompts com ferramentas de IA |

## Approach
1. Corrigir a tabela acima no próprio documento, com os diagramas.
2. Registrar ADRs novos para decisões já tomadas e só descritas em specs: MCP, macOS, pastas virtuais e prompts. Aproveitar
   `docs/specs/redesign/tecnico.md` (D1 a D7) e as specs 12 e 21.
3. Registrar no ADR-04 a exceção das capturas de tela: arquivo novo, nome único, nunca reescrito.
   **Assumido, a confirmar com o autor:** documentar a exceção, em vez de passar as imagens pelo Host.
4. Pôr no topo a data e a versão do aplicativo que o documento descreve.

## Boundaries
- Só documentação. `docs/arquitetura/caderno.md` e `witnix.html` não mudam; se o HTML for gerado do README, gerar de novo.
- Cada afirmação nova é conferida no código, com o caminho citado.
- O repositório é público: sem caminhos pessoais, nomes de reuniões ou links privados.
- Fazer depois dos itens que mudam a arquitetura (32, 33, 37, 40), ou atualizar de novo com eles.

## Acceptance
- Nenhuma linha da tabela acima continua verdadeira.
- Cada projeto da solution aparece no documento, com seu papel em uma linha.

## Verification
- Comparar a lista de projetos de `Witnix.slnx` com a do documento.
- Conferir os diagramas no GitHub.

## Implementation notes
- README atualizado; ADR-17 (MCP), 18 (macOS), 19 (pastas) e 20 (prompts) novos. Também corrigidos, fora da tabela: Worker sai após 45 s ocioso, MSIX e winget, cofre de segredos, escopo, logs.
- O texto sobre os itens 28 a 37 segue as specs, não o código: conferir depois de integrados. O item 40 ficou de fora.
- `witnix.html` não é gerado do README (não há gerador no repositório; um só commit, na 1.0.0). Não mudou e está desatualizado.
- Diagramas não renderizados: conferir no GitHub.
