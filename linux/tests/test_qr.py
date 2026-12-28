import unittest

from lpsbasic import qr

# http://192.168.50.1:81, version 2, level M, mask 2: checked against the "qrcode" library and decoded with a
# QR reader. windows/tests/Tests.cs checks the C# encoder against the same rows.
REFERENCE = [
    "1111111001001100001111111",
    "1000001000101111001000001",
    "1011101011111001001011101",
    "1011101011000101101011101",
    "1011101010000010001011101",
    "1000001010010001101000001",
    "1111111010101010101111111",
    "0000000011000011100000000",
    "1011111001110101101111100",
    "1000010110111110010000010",
    "1110101100101101001101011",
    "0010110011000000100010001",
    "0111111011010100001110111",
    "1000100011001110000001010",
    "1011011001000001010101011",
    "1010000101101001000001001",
    "1010111011001100111110100",
    "0000000010100010100011100",
    "1111111001011000101011111",
    "1000001011110011100011000",
    "1011101011110001111111111",
    "1011101010101101101110111",
    "1011101011000110010000101",
    "1000001001001100101111001",
    "1111111010001011011111111",
]


class QrTest(unittest.TestCase):
    def test_reference_symbol(self):
        m = qr.encode("http://192.168.50.1:81")
        self.assertEqual(["".join("1" if b else "0" for b in row) for row in m], REFERENCE)

    def test_sizes_and_finder_patterns(self):
        for text, size in (("http://192.168.50.1", 25), ("x" * 100, 41), ("x" * 213, 57)):
            m = qr.encode(text)
            self.assertEqual((len(m), len(m[0])), (size, size), text[:10])
            for cx, cy in ((0, 0), (size - 7, 0), (0, size - 7)):     # 7x7 finder: dark ring, dark centre
                self.assertTrue(all(m[cy][cx + i] and m[cy + 6][cx + i] for i in range(7)))
                self.assertTrue(all(m[cy + 2 + i][cx + 2 + j] for i in range(3) for j in range(3)))
        with self.assertRaises(ValueError):
            qr.encode("x" * 214)


if __name__ == "__main__":
    unittest.main()
