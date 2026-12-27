// The cover Apple Music itself shows, read from Windows (see SmtcReader). The hover popup and the history use it
// directly. Discord needs a web link, so if nobody else has the cover it can be uploaded once per album to
// catbox.moe - only when "upload covers" is switched on in Settings (off by default: the links are public).
// C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ITunesScrobbler
{
    static class LocalArt
    {
        static readonly object gate = new object();
        static readonly HashSet<string> done = new HashSet<string>();                       // albums read since the app started
        static readonly Dictionary<string, byte[]> jpegs = new Dictionary<string, byte[]>();   // ready to upload
        static string songId = "", lastKey = "";
        static byte[] lastData;
        static int polls;

        public static Action<Track> Arrived;   // a new cover is there (the Discord status may be waiting for it)

        // Called for every poll of a playing song. The picture can still be the previous song's for a moment after
        // a change, so it's only read from the second poll on, and not forever if the player doesn't give one.
        public static bool Wants(Track t)
        {
            lock (gate)
            {
                if (t.Id != songId) { songId = t.Id; polls = 0; }
                polls++;
                return polls >= 2 && polls <= 6 && !done.Contains(Covers.Key(t));
            }
        }

        public static void Got(Track t, byte[] data)
        {
            if (data == null || data.Length < 100) return;
            string k = Covers.Key(t);
            lock (gate)
            {
                // exactly the same picture as the album before: probably not updated yet, so look again later
                if (k != lastKey && lastData != null && polls < 5 && data.Length == lastData.Length && data.SequenceEqual(lastData)) return;
                lastKey = k; lastData = data;
                done.Add(k);
            }
            try
            {
                Covers.SetLocal(t, data);
                byte[] jpg = Jpeg(data, 512);
                lock (gate) { if (jpegs.Count > 30) jpegs.Clear(); jpegs[k] = jpg; }
                Diag.Once("local-art", "Covers: using the pictures Apple Music shows");
                var a = Arrived; if (a != null) a(t);
            }
            catch (Exception ex) { Diag.Once("local-art-bad", "Apple Music's cover couldn't be used: " + ex.Message); }
        }

        public static byte[] JpegFor(Track t)
        {
            byte[] b;
            lock (gate) return jpegs.TryGetValue(Covers.Key(t), out b) ? b : null;
        }

        // the middle square, at most size x size
        internal static Bitmap Square(Image src, int size)
        {
            int side = Math.Min(src.Width, src.Height);
            var b = new Bitmap(size, size);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, size, size), new Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side), GraphicsUnit.Pixel);
            }
            return b;
        }

        // drawn afresh, so nothing but the picture itself (no file name, no metadata) gets uploaded
        static byte[] Jpeg(byte[] data, int max)
        {
            using (var ms = new MemoryStream(data))
            using (var src = Image.FromStream(ms))
            using (var b = Square(src, Math.Min(max, Math.Min(src.Width, src.Height))))
            using (var o = new MemoryStream())
            using (var p = new EncoderParameters(1))
            {
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                b.Save(o, ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg"), p);
                return o.ToArray();
            }
        }
    }

    static class CoverUpload
    {
        static string endpoint = "https://catbox.moe/user/api.php";
        static DateTime nextTry = DateTime.MinValue;

        public static bool IsOurs(string url) { return url.StartsWith("https://files.catbox.moe/", StringComparison.OrdinalIgnoreCase); }

        // returns the link, or null (then it's left alone for 10 minutes)
        public static string Send(byte[] jpg, string what)
        {
            if (DateTime.UtcNow < nextTry) return null;
            try
            {
                string b = "----vsscrobbler" + Guid.NewGuid().ToString("N");
                byte[] head = Encoding.ASCII.GetBytes("--" + b + "\r\nContent-Disposition: form-data; name=\"reqtype\"\r\n\r\nfileupload\r\n--" + b +
                    "\r\nContent-Disposition: form-data; name=\"fileToUpload\"; filename=\"cover.jpg\"\r\nContent-Type: image/jpeg\r\n\r\n");
                byte[] tail = Encoding.ASCII.GetBytes("\r\n--" + b + "--\r\n");
                var rq = (HttpWebRequest)WebRequest.Create(endpoint);
                rq.Method = "POST"; rq.Timeout = 20000; rq.ReadWriteTimeout = 20000;
                rq.UserAgent = "VsLastfmScrobbler/" + Program.Version;
                rq.ContentType = "multipart/form-data; boundary=" + b;
                rq.ContentLength = head.Length + jpg.Length + tail.Length;
                using (var s = rq.GetRequestStream()) { s.Write(head, 0, head.Length); s.Write(jpg, 0, jpg.Length); s.Write(tail, 0, tail.Length); }
                string text;
                using (var r = rq.GetResponse()) using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) text = sr.ReadToEnd().Trim();
                if (!Regex.IsMatch(text, "^https://files\\.catbox\\.moe/[A-Za-z0-9_.-]+$")) throw new Exception("unexpected answer: " + (text.Length > 80 ? text.Substring(0, 80) : text));
                Log.Write("Cover uploaded for Discord: " + what + " -> " + text);
                return text;
            }
            catch (Exception ex)
            {
                nextTry = DateTime.UtcNow.AddMinutes(10);
                Diag.Once("cover-upload:" + ex.Message, "Cover upload didn't work (will try again later): " + ex.Message);
                return null;
            }
        }
    }
}
