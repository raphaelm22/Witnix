---
title: Design system grafite/violeta
status: done
plan: docs/specs/plan.md#3
baseline: 1783dc79026d21d68234f136d3b10282dede42d1
---

## Intent
Aplicar o design system "proposto" do protótipo aprovado (`redesign/prototipo.dc.html`) ao app: neutros grafite no lugar
dos azulados, violeta mantido, vozes menos neon com avatar tingido, "Gravar" sem brilho, raio 12 → 10.
Só aparência; o layout novo vem nos itens 7 e 8.

## Code map
- `src/Witnix.App/App.axaml`, `Theming/Themes.cs`, `Theming/*.axaml`, estilos das Views
- `redesign/tecnico.md` D6 · `redesign/fatias-e-aceite.md` F2

## Boundaries
- Trocar valores mantendo as chaves; sem tema novo; `ThemeChoice` e o valor salvo não mudam. Inter mantida.
- Sem mudança de layout, textos ou comportamento.

## Edge cases
| Caso | Esperado |
|---|---|
| Temas escuro, claro e "Sistema" | os três seguem o protótipo |
| Configurações, primeiro uso, avisos de reunião, descartar | mesmas cores |
| Estados hover, foco, selecionado, desabilitado, gravando, erro | legíveis e distintos |
| Mais falantes que cores | cores se repetem sem perder contraste |

## Acceptance
- Texto ≥ 4,5:1 e ícones/bordas de foco ≥ 3:1 nos dois temas, verificado por teste sobre os recursos.
- Capturas antes e depois para o usuário aprovar.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Capturas com `WITNIX_SCREENSHOTS`, antes e depois.

## Implementation notes

- Tokens trocados em `App.axaml` (valores do protótipo "Proposto"), raio de superfície 10, título 22. Sem brilho: `ShadowRecord`,
  `ShadowAccent` e `OnAvatar` saíram por falta de uso.
- Chaves novas: `SpeakerSoft0..7`/`SpeakerSoftUnknown` (avatar tingido, mistura do protótipo sobre `SurfaceLow`), `Mark` (achado da
  busca) e overrides de cores do FluentTheme que destoavam ou reprovavam: foco, placeholder, fundo de campos, marcas de
  checkbox/toggle/radio (branco sobre o violeta claro dava 2,21:1).
- `ThemeContrastTests` cobre os recursos; antes da troca reprovava nos dois temas.
- Placeholder: o template do FluentTheme aplica opacidade 0,5, que o teste de recursos não vê; um estilo com pseudo-classe a remove
  (sem condição ele perde para o template) e há teste próprio em `MainWindowTests`.
- Fora do protótipo: `Speaker6`, `Speaker7`, `SpeakerUnknown`, `GoodSoft` e os hovers (o protótipo não os define); a fala atual mantém
  a borda violeta, para não ficar igual ao hover; `TextFaint` vira `TextMuted` em linha selecionada (4,46:1 no escuro).
- Decorativos abaixo de 3:1, como no protótipo: hairlines e `WaveRest`.
- Screenshots de `docs/`, loja e site ficaram desatualizados (D6 do `tecnico.md`).
