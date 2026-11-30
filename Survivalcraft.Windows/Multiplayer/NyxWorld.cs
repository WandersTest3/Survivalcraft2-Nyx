using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace Nyx
{
    public static class NyxWorld
    {
        public static XElement FindNamedValues(XElement parent, string name)
        {
            return parent?.Elements("Values").FirstOrDefault(e => (string)e.Attribute("Name") == name);
        }

        public static XElement FindPlayersSubsystem(XElement project)
        {
            return FindNamedValues(project.Element("Subsystems"), "Players");
        }

        public static bool IsPlayerEntity(XElement entity)
        {
            var player = FindNamedValues(entity, "Player");
            return player != null && player.Elements("Value").Any(v => (string)v.Attribute("Name") == "PlayerIndex");
        }

        public static List<XElement> PlayerEntities(XElement project)
        {
            var entities = project.Element("Entities");
            if (entities == null) return new List<XElement>();
            return entities.Elements("Entity").Where(IsPlayerEntity).ToList();
        }

        static void SetValue(XElement parent, string name, string type, string value)
        {
            var node = parent.Elements("Value").FirstOrDefault(e => (string)e.Attribute("Name") == name);
            if (node == null)
            {
                node = new XElement("Value", new XAttribute("Name", name), new XAttribute("Type", type), new XAttribute("Value", value));
                parent.Add(node);
            }
            else
            {
                node.SetAttributeValue("Value", value);
            }
        }

        static string GetValue(XElement parent, string name)
        {
            return (string)parent?.Elements("Value").FirstOrDefault(e => (string)e.Attribute("Name") == name)?.Attribute("Value");
        }

        public static XElement MergeForClient(XElement hostProject, XElement previousClientProject)
        {
            var project = new XElement(hostProject);
            var entities = project.Element("Entities");
            if (entities == null)
            {
                entities = new XElement("Entities", new XAttribute("NextID", 1000001));
                project.Add(entities);
            }
            foreach (var e in PlayerEntities(project)) e.Remove();

            var players = FindPlayersSubsystem(project);
            if (players == null)
            {
                var subsystems = project.Element("Subsystems");
                if (subsystems == null)
                {
                    subsystems = new XElement("Subsystems");
                    project.AddFirst(subsystems);
                }
                players = new XElement("Values", new XAttribute("Name", "Players"));
                subsystems.Add(players);
            }
            var playerList = FindNamedValues(players, "Players");
            if (playerList == null)
            {
                playerList = new XElement("Values", new XAttribute("Name", "Players"));
                players.Add(playerList);
            }
            playerList.RemoveNodes();

            var previousPlayers = previousClientProject != null ? FindPlayersSubsystem(previousClientProject) : null;
            var previousList = FindNamedValues(previousPlayers, "Players");
            if (previousList == null || !previousList.Elements().Any())
            {
                return project;
            }

            foreach (var p in previousList.Elements()) playerList.Add(new XElement(p));
            string next = GetValue(previousPlayers, "NextPlayerIndex");
            if (next != null) SetValue(players, "NextPlayerIndex", "int", next);

            int nextId = 1000001;
            int.TryParse((string)entities.Attribute("NextID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out nextId);
            int maxId = entities.Elements("Entity").Select(e => (int?)e.Attribute("Id") ?? 0).DefaultIfEmpty(0).Max();
            if (nextId <= maxId) nextId = maxId + 1;
            foreach (var e in PlayerEntities(previousClientProject))
            {
                var copy = new XElement(e);
                copy.SetAttributeValue("Id", nextId.ToString(CultureInfo.InvariantCulture));
                nextId++;
                entities.Add(copy);
            }
            entities.SetAttributeValue("NextID", nextId.ToString(CultureInfo.InvariantCulture));
            return project;
        }

        public static string SanitizeId(string worldId)
        {
            var chars = (worldId ?? string.Empty).Where(c => char.IsLetterOrDigit(c) || c == '-').Take(64).ToArray();
            return chars.Length == 0 ? "mundo" : new string(chars);
        }

        public static bool TryParseAddress(string text, int defaultPort, out string host, out int port)
        {
            host = null;
            port = defaultPort;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim();
            int slash = text.IndexOf("://", StringComparison.Ordinal);
            if (slash >= 0) text = text.Substring(slash + 3);
            text = text.TrimEnd('/');
            if (text.StartsWith("[", StringComparison.Ordinal))
            {
                int end = text.IndexOf(']');
                if (end < 0) return false;
                host = text.Substring(1, end - 1);
                var rest = text.Substring(end + 1);
                if (rest.StartsWith(":", StringComparison.Ordinal) && !int.TryParse(rest.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out port)) return false;
            }
            else
            {
                int colon = text.LastIndexOf(':');
                if (colon > 0 && text.IndexOf(':') == colon)
                {
                    host = text.Substring(0, colon);
                    if (!int.TryParse(text.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out port)) return false;
                }
                else if (colon > 0)
                {
                    if (!System.Net.IPAddress.TryParse(text, out var v6) || v6.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return false;
                    host = text;
                }
                else
                {
                    host = text;
                }
            }
            if (string.IsNullOrWhiteSpace(host) || host.Contains(' ') || host.Length > 253) return false;
            return port > 0 && port < 65536;
        }
    }
}
