using System.Runtime.InteropServices;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// A fictional library for the docs screenshots: people, companies and meetings are made up.
static class ScreenshotData
{
    public sealed record Line(double Start, double End, string Speaker, string Text);

    /// Today's meetings start Hour:Minute before now (rounded to the half hour), so they read
    /// as earlier today whenever the screenshots are made; older ones at that time of day.
    public sealed record Meeting(
        int DaysAgo, int Hour, int Minute, int Minutes, string Title, string[] Tags,
        Line[] Lines, string? Notes = null, bool Audio = false, string? Folder = null);

    public const string Me = "SPEAKER_00";

    public static readonly Dictionary<string, string> People = new()
    {
        ["SPEAKER_00"] = "Ana Souza",
        ["SPEAKER_01"] = "Bruno Lima",
        ["SPEAKER_02"] = "Carla Mendes",
        ["SPEAKER_03"] = "Diego Rocha",
    };

    /// Writes the meetings as the Host would leave them: metadata, transcript, names, notes, audio.
    public static void Write(string root, string language)
    {
        foreach (var m in language == "en" ? English : Portuguese)
        {
            var now = DateTime.Now;
            var halfHour = now.Date.AddMinutes(Math.Floor(now.TimeOfDay.TotalMinutes / 30) * 30);
            var started = m.DaysAgo == 0
                ? Later(halfHour.AddHours(-m.Hour).AddMinutes(-m.Minute), EarlyToday(now, m))
                : DateTime.Today.AddDays(-m.DaysAgo).AddHours(m.Hour).AddMinutes(m.Minute);
            var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
            var seconds = m.Minutes * 60 + 12;
            var meta = RecordingMetadata.Start(rec, started);
            meta.Stop(started.AddSeconds(seconds), seconds, new Dictionary<string, string>());
            meta.Name = m.Title;
            meta.Tags = m.Tags;
            if (m.Folder is { } folder) meta.Node["folder"] = folder;
            rec.WriteMetadata(meta);
            if (m.Audio) WriteSpeech(rec.PathOf("combined_audio.wav"), seconds);
            var t = Transcript.Create(language == "en" ? "en" : "pt", seconds);
            foreach (var l in m.Lines) t.Add(l.Start, l.End, l.Text, l.Speaker);
            rec.WriteSpeakerNames(m.Lines.Select(l => l.Speaker).Distinct().ToDictionary(s => s, s => People[s]));
            rec.SaveTranscript(t);
            if (m.Notes is { } notes) File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), notes);
        }
    }

    /// Run in the small hours, today's meetings would fall on yesterday: they are kept just
    /// after midnight instead, the one that started later still later.
    static DateTime EarlyToday(DateTime now, Meeting m) => now.Date.AddMinutes(Math.Max(0, 24 * 60 - (m.Hour * 60 + m.Minute)) / 60.0);

    static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    /// A recording in progress, as the Host starts one.
    public static string StartLive(string root, DateTime started, string title)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Name = title;
        rec.WriteMetadata(meta);
        return rec.Directory;
    }

    /// Speech-like loudness for the waveform: turns of varying level, syllables and short pauses.
    static void WriteSpeech(string path, double seconds)
    {
        const int rate = 8000;
        var n = (int)(seconds * rate);
        var samples = new short[n];
        var random = new Random(42);
        double turn = 0.7, block = 0.5, nextTurn = 0;
        const int blockSamples = rate / 5;
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / rate;
            if (i % blockSamples == 0)
            {
                // a turn lasts from seconds to a minute or two, at its own loudness, sometimes silent
                if (t >= nextTurn)
                {
                    turn = random.NextDouble() < 0.12 ? 0.03 : 0.2 + 0.8 * random.NextDouble();
                    nextTurn = t + 10 + random.NextDouble() * 80;
                }
                block = random.NextDouble() < 0.1 ? 0.03 : turn * (0.6 + 0.4 * random.NextDouble());
            }
            samples[i] = (short)(block * 14000 * Math.Sin(2 * Math.PI * 180 * t));
        }
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8);
        w.Write(36 + n * 2);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(n * 2);
        w.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
    }

    static Line L(double s, double e, int speaker, string text) => new(s, e, $"SPEAKER_{speaker:00}", text);

    static readonly Meeting[] English =
    [
        new(0, 1, 30, 38, "Sprint 42 planning", ["Product", "Engineering"],
        [
            L(2.1, 6.8, 0, "Morning, everyone. Let's start with what's left from last sprint."),
            L(7.0, 11.5, 0, "Bruno, how did the payment retries go?"),
            L(12.0, 19.4, 1, "Almost done. The retry queue is merged, but I still need to handle cards that expire in the middle of a retry."),
            L(19.6, 24.0, 1, "I'd say one more day, two at most."),
            L(24.5, 27.9, 0, "Okay. Let's keep it in this sprint, then."),
            L(28.4, 37.2, 2, "On the design side, the new checkout screens are ready for review. I shared the prototype in the channel yesterday."),
            L(37.4, 43.0, 2, "The main change is that the pricing summary now stays visible while you scroll."),
            L(43.6, 52.8, 3, "That should help with the drop-off we saw on the payment step. Do we have a baseline to compare against?"),
            L(53.1, 59.0, 2, "Yes, about thirty-one percent abandon on that screen today."),
            L(59.6, 66.2, 0, "Great. So the goal for sprint 42 is to ship mobile checkout to ten percent of users and watch that number."),
            L(66.4, 70.1, 0, "Diego, can you own the rollout?"),
            L(70.8, 79.5, 3, "Sure. I'll set up the feature flag and run a load test before Thursday, so the catalog latency doesn't surprise us again."),
            L(80.0, 86.4, 1, "About that: the cache fix went out on Friday. P95 is back under two hundred milliseconds."),
            L(86.9, 92.0, 0, "Nice work. Let's write down the action items before we move on."),
        ],
        """
        # Sprint 42 goals
        - Ship mobile checkout to **10% of users**
        - Keep catalog P95 under 200 ms

        ## Action items
        - [ ] Bruno: finish payment retries (expired cards)
        - [x] Carla: share checkout prototype for review
        - [ ] Diego: feature flag + load test before Thursday

        Baseline: 31% drop-off on the payment step (00:53)
        Rollout owner decided at 01:06
        """, Audio: true, Folder: "Product/Sprints"),
        new(0, 3, 0, 27, "Weekly 1:1 — Bruno", ["1-on-1"],
        [
            L(1.5, 6.0, 0, "How was your week? You were deep in the payments work."),
            L(6.4, 14.8, 1, "Busy, but good. The retry logic was trickier than I expected, mostly because of how the provider reports timeouts."),
            L(15.2, 21.0, 0, "Do you need help there, or is it just time?"),
            L(21.5, 28.9, 1, "Mostly time. But I'd like to pair with Diego on the load test, I've never set one up."),
        ]),
        new(1, 15, 0, 52, "Acme Corp onboarding", ["Clients"],
        [
            L(3.0, 9.4, 0, "Thanks for joining. Today we'll walk through the setup and your first recordings."),
            L(9.8, 18.2, 2, "Before we start: Acme has around forty people in the support team. Does the pricing tier we discussed cover all of them?"),
            L(18.6, 25.1, 0, "It does. And everything is transcribed on your own machines, so nothing leaves the building."),
            L(25.6, 31.0, 2, "That's the part our security team cared about most."),
        ], Folder: "Clients/Acme"),
        new(1, 11, 0, 44, "Mobile checkout review", ["Design", "Product"],
        [
            L(1.2, 8.8, 2, "Here's the flow again, with the address step merged into payment."),
            L(9.1, 15.6, 3, "I like it. Can we test the sticky pricing summary on smaller phones?"),
            L(16.0, 21.4, 2, "Yes, I'll add the compact variant to the prototype."),
        ], Folder: "Product"),
        new(3, 14, 30, 35, "Interview — Blue Harbor", ["Research"],
        [
            L(2.4, 10.2, 0, "What made you look for a new tool in the first place?"),
            L(10.8, 19.6, 3, "Honestly, our notes were all over the place. And the pricing page of the last tool we tried was confusing."),
            L(20.0, 26.5, 0, "What would a good week look like with the new one?"),
        ], Folder: "Clients/Blue Harbor"),
        new(6, 16, 0, 61, "Quarterly roadmap review", ["Product"],
        [
            L(4.0, 12.5, 0, "Three themes for next quarter: search, sharing and usage-based pricing."),
            L(13.0, 20.8, 1, "Search first, please. Support asks about it every week."),
            L(21.2, 27.0, 3, "Agreed. Sharing can wait until the permissions model is done."),
        ], Folder: "Product"),
    ];

    static readonly Meeting[] Portuguese =
    [
        new(0, 1, 30, 38, "Planejamento da sprint 42", ["Produto", "Engenharia"],
        [
            L(2.1, 6.8, 0, "Bom dia, pessoal. Vamos começar pelo que sobrou da última sprint."),
            L(7.0, 11.5, 0, "Bruno, como ficaram as novas tentativas de pagamento?"),
            L(12.0, 19.4, 1, "Quase pronto. A fila de tentativas já está no main, mas ainda falta tratar cartões que vencem no meio de uma tentativa."),
            L(19.6, 24.0, 1, "Diria mais um dia, dois no máximo."),
            L(24.5, 27.9, 0, "Certo. Então fica nesta sprint."),
            L(28.4, 37.2, 2, "Do lado do design, as telas novas do checkout estão prontas para revisão. Compartilhei o protótipo no canal ontem."),
            L(37.4, 43.0, 2, "A principal mudança é que o resumo de preços fica visível enquanto a pessoa rola a tela."),
            L(43.6, 52.8, 3, "Isso deve ajudar com o abandono que vimos na etapa de pagamento. Temos uma base para comparar?"),
            L(53.1, 59.0, 2, "Temos, uns trinta e um por cento desistem nessa tela hoje."),
            L(59.6, 66.2, 0, "Ótimo. Então a meta da sprint 42 é liberar o checkout mobile para dez por cento dos usuários e acompanhar esse número."),
            L(66.4, 70.1, 0, "Diego, você cuida da liberação?"),
            L(70.8, 79.5, 3, "Claro. Configuro a feature flag e rodo um teste de carga antes de quinta, para a latência do catálogo não nos surpreender de novo."),
            L(80.0, 86.4, 1, "Falando nisso: a correção do cache subiu na sexta. O P95 voltou para menos de duzentos milissegundos."),
            L(86.9, 92.0, 0, "Muito bom. Vamos anotar as ações antes de seguir."),
        ],
        """
        # Metas da sprint 42
        - Checkout mobile para **10% dos usuários**
        - P95 do catálogo abaixo de 200 ms

        ## Ações
        - [ ] Bruno: terminar novas tentativas (cartões vencidos)
        - [x] Carla: compartilhar protótipo do checkout
        - [ ] Diego: feature flag + teste de carga até quinta

        Base: 31% de abandono no pagamento (00:53)
        Quem cuida da liberação: 01:06
        """, Audio: true, Folder: "Produto/Sprints"),
        new(0, 3, 0, 27, "1:1 semanal — Bruno", ["1-on-1"],
        [
            L(1.5, 6.0, 0, "Como foi a semana? Você estava mergulhado em pagamentos."),
            L(6.4, 14.8, 1, "Corrida, mas boa. A lógica de novas tentativas deu mais trabalho do que eu esperava."),
            L(15.2, 21.0, 0, "Precisa de ajuda ou é só questão de tempo?"),
        ]),
        new(1, 15, 0, 52, "Onboarding — Acme Corp", ["Clientes"],
        [
            L(3.0, 9.4, 0, "Obrigada por participarem. Hoje vamos passar pela configuração e pelas primeiras gravações."),
            L(9.8, 18.2, 2, "Antes de começar: a Acme tem umas quarenta pessoas no suporte. O plano que conversamos cobre todas?"),
            L(18.6, 25.1, 0, "Cobre. E tudo é transcrito nas máquinas de vocês, nada sai da empresa."),
        ], Folder: "Clientes/Acme"),
        new(1, 11, 0, 44, "Revisão do checkout", ["Design", "Produto"],
        [
            L(1.2, 8.8, 2, "Aqui está o fluxo de novo, com o endereço junto do pagamento."),
            L(9.1, 15.6, 3, "Gostei. Dá para testar o resumo de preços fixo em celulares menores?"),
        ], Folder: "Produto"),
        new(3, 14, 30, 35, "Entrevista — Blue Harbor", ["Pesquisa"],
        [
            L(2.4, 10.2, 0, "O que fez vocês procurarem uma ferramenta nova?"),
            L(10.8, 19.6, 3, "Sinceramente, nossas anotações estavam espalhadas por todo lado."),
        ], Folder: "Clientes/Blue Harbor"),
        new(6, 16, 0, 61, "Roadmap do trimestre", ["Produto"],
        [
            L(4.0, 12.5, 0, "Três temas para o próximo trimestre: busca, compartilhamento e preço por uso."),
            L(13.0, 20.8, 1, "Busca primeiro, por favor. O suporte pede toda semana."),
        ], Folder: "Produto"),
    ];
}
