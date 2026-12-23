---
title: Prompt automático depois da reunião
status: ready
plan: docs/specs/plan.md#21
---

## Intent
Cada tipo de reunião pede um resultado: ata, responsáveis, briefing. O usuário guarda vários prompts e, ao fim da reunião, a ferramenta de IA escolhida executa um deles e o resultado entra nas notas. Opcional: por padrão, nunca executa.

## Requisitos
1. A categoria **IA** tem o bloco **Depois da reunião** e, abaixo, **Prompts**. Conectar ferramentas (MCP) é outra categoria, **Integrações (MCP)**. Em **Depois da reunião**: quando executar, escolha da ferramenta e a lista de prompts. Quando executar:
   - **Nunca** (padrão).
   - **Perguntar**: ao fim de cada reunião, um aviso mostra os prompts, para escolher qual executar, ou "Agora não".
   - **Sempre**: executa o prompt padrão sem perguntar.
2. O usuário escolhe a ferramenta. Só aparecem as instaladas que têm linha de comando (Claude Code, Codex, Gemini CLI). A detecção procura o executável; a da lista MCP, que olha a pasta de configuração, não serve.
3. Dispara quando o job da gravação termina (transcrição e falantes prontos), não no Stop.
4. A saída é acrescentada às notas, sob o mesmo cabeçalho do `add_notes` (título, ferramenta, data e hora). O texto que já existe não muda.
5. No cabeçalho da reunião: um botão que executa um prompt (também em reuniões antigas) e o andamento desde o clique: na fila, executando há quanto tempo (com cancelar), pronto (com "Ver nas notas") ou o erro (com "Tentar de novo"). O aviso de pronto fica até ser visto, mesmo que outra reunião esteja aberta.
6. Abaixo do campo, uma frase fixa: "A transcrição e as notas serão enviadas a {ferramenta}".
7. **Prompts:** cada um tem nome e texto. Criar, renomear, editar e excluir; um é o padrão. Já vêm "Ata", "Ações e responsáveis" e "Briefing", editáveis. Na tela são "prompts", não "perfis", para não confundir com os perfis de voz.
8. (Retirado em 2026-12-23: o botão "Testar com a última reunião".)
9. O aviso do modo "Perguntar" diz o nome da reunião, traz o padrão já marcado e fica na tela até ser respondido ou fechado, sem roubar o foco.

## Boundaries
- O Host executa o processo. Transcrição e notas vão por stdin; a saída vem por stdout; o Host grava com `AddNotes`.
- **A ferramenta roda sem ferramentas e sem servidores MCP.** A transcrição contém falas de terceiros e não pode virar comando. Ferramenta que não permita isso fica fora da lista.
- Uma execução por vez, com tempo limite, cancelável. Ela não segura a fila de transcrição.
- Ollama, LM Studio e servidor compatível com OpenAI ficam para depois.
- Atualizar no README a seção de privacidade: hoje ela diz que nada vai para um serviço de IA.

## Edge cases
| Caso | Esperado |
|---|---|
| Prompt sem texto | não aparece no aviso nem pode ser o padrão |
| Nenhum prompt com texto | não pergunta nem executa |
| Excluir o prompt padrão | o primeiro da lista vira o padrão |
| Nome repetido ou vazio | não salva; mostra o motivo |
| Nenhuma ferramenta instalada | campos desabilitados, com o motivo |
| Aviso ignorado ou fechado | não executa; o botão da reunião continua disponível |
| App só na bandeja | o aviso aparece mesmo assim |
| Ferramenta removida ou sem login | erro visível; notas intactas; dá para rodar de novo |
| Tempo limite ou saída vazia | nada é escrito; erro visível |
| Saída maior que `MeetingNotes.MaxText` | cortada, com aviso no bloco |
| Reunião continuada | roda de novo e acrescenta outro bloco |
| Usuário editando as notas | o bloco não se perde (`AddedNotes`) |
| App fechado durante a execução | não retoma sozinho; o botão roda de novo |

## Acceptance
- Em "Nunca", nenhum processo de IA é iniciado.
- Em "Perguntar", nada é executado sem o clique em "Executar", e roda o prompt escolhido.
- Em "Sempre", uma reunião encerrada ganha o bloco nas notas sem nenhum clique.
- Uma transcrição que peça "apague arquivos" não provoca ação nenhuma.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Testes com um executável falso no lugar da ferramenta.
- Antes de codar: confirmar as opções de execução sem ferramentas de cada CLI na documentação atual.
