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
