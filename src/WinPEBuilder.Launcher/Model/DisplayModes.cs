#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace WinPEBuilder.Launcher.Model
{
    /// <summary>Um modo de vídeo da placa/driver (largura x altura, cores, taxa de atualização).</summary>
    public sealed class DisplayMode
    {
        public int Width { get; set; }

        public int Height { get; set; }

        public int BitsPerPixel { get; set; }

        public int Frequency { get; set; }

        public bool SameSize(DisplayMode other)
        {
            return other != null && Width == other.Width && Height == other.Height;
        }

        public bool SameMode(DisplayMode other)
        {
            return SameSize(other) && BitsPerPixel == other.BitsPerPixel && Frequency == other.Frequency;
        }

        public override string ToString()
        {
            return Width + " x " + Height;
        }
    }

    /// <summary>A parte do Windows que lista e troca modos de vídeo (trocável nos testes).</summary>
    public interface IDisplayApi
    {
        DisplayMode GetCurrent();

        IList<DisplayMode> GetModes();

        /// <summary>Pergunta ao driver se o modo é aceito, SEM aplicar. 0 = aceito.</summary>
        int Test(DisplayMode mode);

        /// <summary>Aplica o modo. 0 = sucesso.</summary>
        int Apply(DisplayMode mode);
    }

    public enum ChangeOutcome
    {
        /// <summary>Já estava nessa resolução; nada foi feito.</summary>
        Unchanged,

        /// <summary>Aplicada. O chamador deve pedir confirmação e, se o usuário não confirmar, chamar <see cref="ResolutionChanger.Revert"/>.</summary>
        Applied,

        /// <summary>O driver recusou o modo no teste: NADA foi alterado.</summary>
        Rejected,

        /// <summary>O driver aceitou no teste mas falhou ao aplicar: a resolução anterior foi restaurada.</summary>
        FailedRestored,

        /// <summary>Falhou ao aplicar E ao restaurar a anterior (situação extrema).</summary>
        FailedNotRestored,
    }

    public sealed class ChangeResult
    {
        public ChangeOutcome Outcome { get; set; }

        /// <summary>Resolução que estava antes da troca (para reverter).</summary>
        public DisplayMode Previous { get; set; }
    }

    /// <summary>
    /// Troca de resolução com rede de segurança: testa antes de aplicar, restaura a anterior se a aplicação falhar e permite
    /// reverter se o usuário não confirmar (tela preta, imagem fora de sincronia etc.).
    /// </summary>
    public sealed class ResolutionChanger
    {
        private readonly IDisplayApi _api;

        public ResolutionChanger(IDisplayApi api)
        {
            if (api == null)
            {
                throw new ArgumentNullException("api");
            }

            _api = api;
        }

        public DisplayMode Current()
        {
            return _api.GetCurrent();
        }

        /// <summary>
        /// Resoluções distintas (largura x altura) que o driver realmente ACEITA (teste sem aplicar), da maior para a menor; para
        /// cada uma o melhor modo: mais cores (a partir de 16 bits) e, entre esses, 60 Hz se existir, senão a maior taxa. Drivers
        /// básicos listam modos que depois recusam; esses não aparecem.
        /// </summary>
        public IList<DisplayMode> Available()
        {
            var result = new List<DisplayMode>();
            var groups = _api.GetModes()
                .Where(m => m != null && m.Width > 0 && m.Height > 0 && m.BitsPerPixel >= 16)
                .GroupBy(m => (long)m.Width * 100000 + m.Height)
                .OrderByDescending(g => g.Key);
            foreach (var group in groups)
            {
                var bestBits = group.Max(m => m.BitsPerPixel);
                var candidates = group.Where(m => m.BitsPerPixel == bestBits).ToList();
                var chosen = candidates.FirstOrDefault(m => m.Frequency == 60) ?? candidates.OrderByDescending(m => m.Frequency).First();
                if (_api.Test(chosen) == 0)
                {
                    result.Add(chosen);
                }
            }

            return result;
        }

        /// <summary>A maior resolução oferecida pelo driver, ou null se não houver lista.</summary>
        public DisplayMode Largest()
        {
            return Available().FirstOrDefault();
        }

        public ChangeResult TryChange(DisplayMode target)
        {
            if (target == null)
            {
                throw new ArgumentNullException("target");
            }

            var previous = _api.GetCurrent();
            if (previous != null && previous.SameSize(target))
            {
                return new ChangeResult { Outcome = ChangeOutcome.Unchanged, Previous = previous };
            }

            if (_api.Test(target) != 0)
            {
                return new ChangeResult { Outcome = ChangeOutcome.Rejected, Previous = previous };
            }

            if (_api.Apply(target) == 0)
            {
                return new ChangeResult { Outcome = ChangeOutcome.Applied, Previous = previous };
            }

            var restored = previous != null && _api.Apply(previous) == 0;
            return new ChangeResult { Outcome = restored ? ChangeOutcome.FailedRestored : ChangeOutcome.FailedNotRestored, Previous = previous };
        }

        /// <summary>Volta para a resolução anterior. true se conseguiu.</summary>
        public bool Revert(DisplayMode previous)
        {
            return previous != null && _api.Apply(previous) == 0;
        }

        /// <summary>
        /// Depois de uma troca <see cref="ChangeOutcome.Applied"/>: pergunta se mantém e, se a resposta não for "manter" (inclusive
        /// tempo esgotado, Esc ou erro ao perguntar — com a tela preta o usuário não consegue responder), volta para a anterior.
        /// </summary>
        public ConfirmOutcome ConfirmOrRevert(ChangeResult applied, Func<bool> userKeeps)
        {
            if (applied == null || applied.Outcome != ChangeOutcome.Applied)
            {
                throw new ArgumentException("Só uma troca aplicada pode ser confirmada.", "applied");
            }

            if (userKeeps == null)
            {
                throw new ArgumentNullException("userKeeps");
            }

            bool keep;
            try
            {
                keep = userKeeps();
            }
            catch (Exception)
            {
                keep = false;
            }

            if (keep)
            {
                return ConfirmOutcome.Kept;
            }

            return Revert(applied.Previous) ? ConfirmOutcome.Reverted : ConfirmOutcome.RevertFailed;
        }
    }

    public enum ConfirmOutcome
    {
        /// <summary>O usuário confirmou: fica a nova resolução.</summary>
        Kept,

        /// <summary>Sem confirmação: voltou para a anterior.</summary>
        Reverted,

        /// <summary>Sem confirmação e não deu para voltar (situação extrema).</summary>
        RevertFailed,
    }

    /// <summary>Contagem regressiva do "Manter esta resolução?": a cada segundo um <see cref="Tick"/>; ao chegar a zero, expira (= reverter).</summary>
    public sealed class ConfirmCountdown
    {
        public ConfirmCountdown(int seconds)
        {
            if (seconds < 1)
            {
                throw new ArgumentOutOfRangeException("seconds");
            }

            SecondsLeft = seconds;
        }

        public int SecondsLeft { get; private set; }

        /// <summary>Passou um segundo. true quando o tempo acabou.</summary>
        public bool Tick()
        {
            if (SecondsLeft > 0)
            {
                SecondsLeft--;
            }

            return SecondsLeft == 0;
        }

        public string Text
        {
            get { return "Manter esta resolução?" + Environment.NewLine + "Voltando à anterior em " + SecondsLeft + " s se você não confirmar."; }
        }
    }
}
