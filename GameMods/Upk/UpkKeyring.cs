// RL Launcher - UpkKeyring.cs
// Copyright (C) 2026 distresss
// Portions derived from RocketSwap (https://github.com/RocketSwapDev/RocketSwap),
// Copyright (C) RocketSwap contributors. Licensed under GPL-3.0.
// Changes: ported/adapted to C#/.NET and integrated into RL Launcher.
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.IO;

namespace RLLauncher.GameMods
{
    // The package keys file: one base64-encoded AES key per line. R_L_L never contains any keys itself;
    // the path to a keys file the user already has is passed in. Messages here never repeat key text.
    internal sealed class UpkKeyring
    {
        private readonly List<byte[]> _keys;

        public UpkKeyring(IEnumerable<byte[]> keys)
        {
            _keys = keys.ToList();
            if (_keys.Count == 0)
                throw new UpkFormatException("The keys file holds no keys.");

            foreach (var key in _keys)
            {
                if (key.Length is not (16 or 24 or 32))
                    throw new UpkFormatException("A key has an unsupported length.");
            }
        }

        public IReadOnlyList<byte[]> Keys => _keys;

        public int Count => _keys.Count;

        public static UpkKeyring Load(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("The keys file was not found: " + path);

            var keys = new List<byte[]>();
            var lineNumber = 0;
            foreach (var raw in File.ReadLines(path))
            {
                lineNumber++;
                var line = raw.Trim();
                if (line.Length == 0)
                    continue;

                byte[] key;
                try
                {
                    key = Convert.FromBase64String(line);
                }
                catch (FormatException)
                {
                    throw new UpkFormatException($"Line {lineNumber} of the keys file isn't a valid key.");
                }

                if (key.Length is not (16 or 24 or 32))
                    throw new UpkFormatException($"Line {lineNumber} of the keys file isn't a valid key length.");

                keys.Add(key);
            }

            return new UpkKeyring(keys);
        }
    }
}
