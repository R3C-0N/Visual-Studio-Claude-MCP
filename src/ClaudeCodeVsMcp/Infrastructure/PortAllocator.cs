using System;
using System.Net;
using System.Net.Sockets;

namespace ClaudeCodeVsMcp.Infrastructure
{
    /// <summary>
    /// Allocation du port d'ecoute.
    ///
    /// HttpListener n'accepte PAS le port 0 : le prefixe doit nommer un port explicite et
    /// aucune API ne permet de relire le port reellement lie. On balaye donc une plage
    /// jusqu'a ce que Start() reussisse, ce qui est aussi le test de disponibilite le plus fiable.
    ///
    /// Windows peut reserver des blocs entiers de ports (exclusions Hyper-V / WinNAT, voir
    /// "netsh interface ipv4 show excludedportrange protocol=tcp") qui recouvrent toute la plage.
    /// Dans ce cas on se replie sur un port choisi par le systeme, qui evite les plages exclues.
    /// </summary>
    internal static class PortAllocator
    {
        internal const int InstancePortFirst = 51234;
        internal const int InstancePortLast = 51299;

        /// <summary>Port fixe du hub : c'est l'URL stable que Claude Code garde en configuration.</summary>
        internal const int DefaultHubPort = 5230;

        internal static string PrefixFor(int port)
        {
            // Adresse litterale de boucle locale : evite d'avoir besoin d'une urlacl ou de droits admin,
            // contrairement a "+" ou "*".
            //
            // Le prefixe couvre la RACINE et non "/mcp/" : HttpListener exige que le chemin demande
            // commence par le prefixe, donc un POST vers ".../mcp" (sans barre finale, ce qu'envoie
            // tout client MCP) ne correspondrait pas a un prefixe "/mcp/". Le routage du chemin est
            // fait dans le serveur.
            return "http://127.0.0.1:" + port + "/";
        }

        /// <summary>
        /// Tente d'ouvrir un listener sur le port demande. Renvoie null si le port est pris.
        /// L'appelant est proprietaire du listener retourne.
        /// </summary>
        internal static HttpListener TryBind(int port)
        {
            int errorCode;
            return TryBind(port, out errorCode);
        }

        /// <summary>Comme TryBind(int), en rendant le code d'erreur Windows de l'echec (0 sinon).</summary>
        internal static HttpListener TryBind(int port, out int errorCode)
        {
            errorCode = 0;
            HttpListener listener = null;
            try
            {
                listener = new HttpListener();
                listener.Prefixes.Add(PrefixFor(port));
                listener.Start();
                return listener;
            }
            catch (HttpListenerException ex)
            {
                errorCode = ex.ErrorCode;
                SafeClose(listener);
                return null;
            }
            catch (ObjectDisposedException)
            {
                SafeClose(listener);
                return null;
            }
        }

        /// <summary>Premier port libre de la plage d'instance.</summary>
        /// <summary>
        /// Premier port libre de la plage d'instance, sinon un port attribue par le systeme.
        /// </summary>
        internal static HttpListener BindFirstFree(out int port)
        {
            var lastError = 0;
            for (var candidate = InstancePortFirst; candidate <= InstancePortLast; candidate++)
            {
                int errorCode;
                var listener = TryBind(candidate, out errorCode);
                if (listener != null)
                {
                    port = candidate;
                    return listener;
                }
                lastError = errorCode;
            }

            ExtensionLog.Info("Plage " + InstancePortFirst + "-" + InstancePortLast + " indisponible (derniere erreur Windows : " +
                              lastError + "). Ports reserves par Windows ? Voir 'netsh interface ipv4 show excludedportrange " +
                              "protocol=tcp'. Repli sur un port attribue par le systeme.");

            // Le port lu peut etre pris entre la fermeture de la sonde et le Start() : quelques essais suffisent.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var candidate = AskSystemForFreePort();
                if (candidate == 0) break;

                var listener = TryBind(candidate);
                if (listener != null)
                {
                    port = candidate;
                    return listener;
                }
            }

            port = 0;
            return null;
        }

        /// <summary>
        /// Port ephemere libre choisi par le systeme : un socket sur le port 0 l'obtient, on le relit
        /// puis on ferme le socket pour laisser HttpListener s'y lier.
        /// </summary>
        private static int AskSystemForFreePort()
        {
            TcpListener probe = null;
            try
            {
                probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                return ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            catch (SocketException)
            {
                return 0;
            }
            finally
            {
                try { probe?.Stop(); } catch (Exception) { /* deja ferme */ }
            }
        }

        private static void SafeClose(HttpListener listener)
        {
            try { listener?.Close(); } catch (Exception) { /* deja ferme */ }
        }
    }
}
