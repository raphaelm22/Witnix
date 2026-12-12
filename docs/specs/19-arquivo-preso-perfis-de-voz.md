---
title: Arquivo preso não é arquivo corrompido (perfis de voz e configurações)
status: review
plan: docs/specs/plan.md#19
baseline: b33389e986dd1d929abb21aeaaaf5a560467c458
---

## Intent
Se `voice_profiles.json` estiver preso por outro programa, `VoiceProfileStore.Load` o trata como corrompido: move para
`.bak`, devolve vazio, e a próxima gravação regrava só a reunião atual, apagando os perfis das outras.
Um arquivo que não pode ser lido deve ficar intacto.

## Code map
- `src/Witnix.Core/VoiceProfiles/VoiceProfileStore.cs` (Load e quem grava depois dele)
- `src/Witnix.Core/IO/JsonFile.cs` (`Read` lança quando não consegue ler; `TryRead` engole)
- `src/Witnix.Core/Settings/AppSettings.cs` (~linha 33, mesmo padrão com `BackupCorrupt`: confirmar)
- Chamadores: `RecordingVoices`, `HostCore`, `JobRunner`, App

## Boundaries
- Só `voice_profiles.json` e `settings.json`. Speaker names e matches ficam fora (registrado no item 1).
- Sem mudar formato, contrato IPC nem UI. `.bak` continua valendo para arquivo realmente corrompido.

## Edge cases
| Caso | Esperado |
|---|---|
| Perfis presos ao nomear um falante | arquivo intacto, sem `.bak`; a operação falha com log, sem derrubar o Host |
| Perfis presos ao apagar um perfil | arquivo intacto, erro visível para quem pediu |
| Perfis presos durante o fim de um job | a transcrição não se perde nem o job falha por causa disso |
| Arquivo solto durante o retry (<1 s) | operação conclui normalmente |
| JSON corrompido ou sem `contributions` | `.bak`, como hoje |
| Arquivo ausente | vazio, sem erro |
| Configurações presas ao abrir ou salvar | não viram padrão nem são sobrescritas |

## Acceptance
- Com o arquivo preso, nenhum perfil de voz e nenhuma configuração é perdido.
- Há teste que falha antes da correção e passa depois.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%. Sem testes pesados de GPU.

## Implementation notes
- Leitura presa lança (`VoiceProfileStore.Load`, `AppSettings.Load`, `SettingsImporter.Import`). Chamadores:

| Chamador | Com a leitura lançando |
|---|---|
| `JobRunner` (fim do job) → `ApplyVoices` | log e aviso no job; a transcrição é salva. Sem o catch, o `IOException` viraria "falha do Worker" (nova tentativa em CPU) |
| `HostCore.SaveSpeakerNames` | nomes salvos, perfis não treinados (log); treinam no próximo salvar da gravação |
| `HostCore.ListVoiceProfiles` / `DeleteVoiceProfile` | erro pelo RPC (`Task.Run`); o App já tratava a lista, agora trata o apagar na linha do perfil |
| `HostCore` (abertura) | espera o arquivo, 1 tentativa/s além do retry, sem servir o pipe; o App desiste após ~30 s (`error.start`) |
| `HostCore.SaveSettings` | erro pelo RPC, arquivo e `Settings` em memória intactos; App mostra `error.save_settings`; o guia inicial registra em log e segue |
| `App` (thread da UI) | `TryLoad` (uma tentativa) na abertura, só para tema/idioma; o aviso de gravação usa as configurações em memória |
| `Mcp` | `Load` com retry; o erro volta na chamada da ferramenta |
| `Worker` | não lê nenhum dos dois |

- O `settings.json` do Python também não pode virar padrão: a importação acontece uma vez só, então o Host espera por ele.
- "Erro visível" ao apagar perfil: texto na própria linha (`voices.delete_failed`), sem elemento novo de tela; idem `error.save_settings` no banner de erro que já existe.
- Fora do escopo: a tela de perfis mostra "nenhum perfil" se a lista não puder ser lida (nada é apagado).
- A chamada de `ApplyVoices` dentro de `RunJobAsync` não tem teste (exige o Worker com modelos); o método é testado direto.

## Revisão (Argos, 2026-12-12): nenhum fix; 410 passaram, 0 falhas, 21 ignorados; 97% das linhas alteradas
Adiados: Host espera sem limite se as configurações nunca puderem ser lidas; aviso do job culpa os perfis quando o que falhou
foi um arquivo da gravação; teste de `voice_matches` não prova um nome novo; teste de retry com margem apertada; `HostLog.Init`
estático no teste; salvamento automático das Configurações só avisa na janela principal; `settings.json` que é pasta passa a lançar.
