// SMAPI-NX builder helpers (compiled by PowerShell's Add-Type, C# 5):
//  - make a 256x256 JPEG Homebrew Menu icon from the icon embedded in the user's own game executable
//  - replace the icon in an NRO's asset section (NACP and RomFS are kept)
// No game data is included in the builder; the icon is read from the user's installation at build time.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace SmapiNx
{
    public static class NxTools
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);
        [DllImport("kernel32.dll")] static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll")] static extern IntPtr LoadResource(IntPtr module, IntPtr res);
        [DllImport("kernel32.dll")] static extern IntPtr LockResource(IntPtr data);
        [DllImport("kernel32.dll")] static extern uint SizeofResource(IntPtr module, IntPtr res);
        delegate bool EnumResNameProc(IntPtr module, IntPtr type, IntPtr name, IntPtr param);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumResourceNames(IntPtr module, IntPtr type, EnumResNameProc proc, IntPtr param);

        const uint LOAD_LIBRARY_AS_DATAFILE = 0x2, LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;
        static readonly IntPtr RT_ICON = (IntPtr)3, RT_GROUP_ICON = (IntPtr)14;

        static byte[] ReadRes(IntPtr module, IntPtr name, IntPtr type)
        {
            IntPtr r = FindResource(module, name, type);
            if (r == IntPtr.Zero) return null;
            uint size = SizeofResource(module, r);
            IntPtr p = LockResource(LoadResource(module, r));
            byte[] b = new byte[size];
            Marshal.Copy(p, b, 0, (int)size);
            return b;
        }

        /// <summary>Largest image of the first icon group in an .exe, as a standalone .ico (one entry).</summary>
        public static byte[] ExtractLargestIconFromExe(string exe)
        {
            IntPtr m = LoadLibraryEx(exe, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
            if (m == IntPtr.Zero) return null;
            try
            {
                IntPtr group = IntPtr.Zero;
                bool found = false;
                EnumResourceNames(m, RT_GROUP_ICON, delegate(IntPtr mod, IntPtr t, IntPtr n, IntPtr p)
                {
                    if (found) return false;
                    // names can be integer ids or strings: copy the string so it outlives the callback
                    group = ((long)n >> 16) == 0 ? n : Marshal.StringToHGlobalUni(Marshal.PtrToStringUni(n));
                    found = true;
                    return false;
                }, IntPtr.Zero);
                if (!found) return null;
                byte[] dir = ReadRes(m, group, RT_GROUP_ICON);
                if (dir == null) return null;
                int count = BitConverter.ToUInt16(dir, 4);
                int best = -1; long bestArea = -1;
                for (int i = 0; i < count; i++)
                {
                    int o = 6 + i * 14;
                    int w = dir[o] == 0 ? 256 : dir[o], h = dir[o + 1] == 0 ? 256 : dir[o + 1];
                    int bpp = BitConverter.ToUInt16(dir, o + 6);
                    long area = (long)w * h * 64 + bpp;
                    if (area > bestArea) { bestArea = area; best = i; }
                }
                if (best < 0) return null;
                int bo = 6 + best * 14;
                ushort id = BitConverter.ToUInt16(dir, bo + 12);
                byte[] img = ReadRes(m, (IntPtr)id, RT_ICON);
                if (img == null) return null;
                // .ico: ICONDIR + one ICONDIRENTRY + image
                using (MemoryStream ms = new MemoryStream())
                using (BinaryWriter bw = new BinaryWriter(ms))
                {
                    bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)1);
                    bw.Write(dir, bo, 12);           // width..bytes in resource
                    bw.Write((uint)22);              // image offset
                    bw.Write(img);
                    bw.Flush();
                    return ms.ToArray();
                }
            }
            finally { FreeLibrary(m); }
        }

        /// <summary>Decode a single- or multi-entry .ico and return its largest image as a bitmap.</summary>
        public static Bitmap IcoToBitmap(byte[] ico)
        {
            int count = BitConverter.ToUInt16(ico, 4);
            int best = 0; int bestW = -1;
            for (int i = 0; i < count; i++)
            {
                int w = ico[6 + i * 16] == 0 ? 256 : ico[6 + i * 16];
                if (w > bestW) { bestW = w; best = i; }
            }
            int e = 6 + best * 16;
            int size = BitConverter.ToInt32(ico, e + 8), off = BitConverter.ToInt32(ico, e + 12);
            // PNG-compressed entry (Vista+ 256x256 icons)
            if (size > 8 && ico[off] == 0x89 && ico[off + 1] == 0x50)
                return new Bitmap(new MemoryStream(ico, off, size));
            using (Icon icon = new Icon(new MemoryStream(ico), bestW, bestW))
                return icon.ToBitmap();
        }

        /// <summary>256x256 JPEG for the Homebrew Menu: the icon centred on a sky-blue background.</summary>
        public static byte[] MakeHomebrewIcon(Bitmap src)
        {
            using (Bitmap dst = new Bitmap(256, 256, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(dst))
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, 256, 256),
                        Color.FromArgb(64, 120, 232), Color.FromArgb(156, 210, 255), 90f))
                        g.FillRectangle(bg, 0, 0, 256, 256);
                    // pixel art: nearest neighbour when scaling up, smooth when scaling down
                    int side = src.Width >= 224 ? 240 : (240 / src.Width) * src.Width;
                    if (side <= 0) side = 240;
                    g.InterpolationMode = src.Width >= side ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    int x = (256 - side) / 2;
                    g.DrawImage(src, new Rectangle(x, x, side, side));
                }
                ImageCodecInfo jpeg = null;
                foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                    if (c.MimeType == "image/jpeg") jpeg = c;
                EncoderParameters p = new EncoderParameters(1);
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                using (MemoryStream ms = new MemoryStream())
                {
                    dst.Save(ms, jpeg, p);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>Replace the icon of an NRO (asset section after the NRO image; NACP and RomFS are kept).</summary>
        public static void SetNroIcon(string nro, byte[] jpeg)
        {
            string tmp = nro + ".icon-tmp";
            using (FileStream f = new FileStream(nro, FileMode.Open, FileAccess.Read))
            using (BinaryReader r = new BinaryReader(f))
            {
                f.Position = 0x10;
                if (r.ReadUInt32() != 0x304F524E) throw new InvalidDataException("not an NRO: " + nro); // "NRO0"
                f.Position = 0x18;
                long nroSize = r.ReadUInt32();
                byte[] nacp = new byte[0];
                long romfsOff = 0, romfsSize = 0;
                if (f.Length >= nroSize + 0x38)
                {
                    f.Position = nroSize;
                    if (r.ReadUInt32() == 0x54455341) // "ASET"
                    {
                        r.ReadUInt32();
                        r.ReadUInt64(); r.ReadUInt64();                       // old icon
                        long nacpOff = (long)r.ReadUInt64(), nacpSize = (long)r.ReadUInt64();
                        romfsOff = (long)r.ReadUInt64(); romfsSize = (long)r.ReadUInt64();
                        if (nacpSize > 0) { f.Position = nroSize + nacpOff; nacp = r.ReadBytes((int)nacpSize); }
                    }
                }
                using (FileStream o = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                using (BinaryWriter w = new BinaryWriter(o))
                {
                    f.Position = 0;
                    Copy(f, o, nroSize);
                    long hdr = 0x38;
                    w.Write(0x54455341u); w.Write(0u);
                    w.Write((ulong)hdr); w.Write((ulong)jpeg.Length);
                    w.Write((ulong)(hdr + jpeg.Length)); w.Write((ulong)nacp.Length);
                    w.Write((ulong)(romfsSize > 0 ? hdr + jpeg.Length + nacp.Length : 0)); w.Write((ulong)romfsSize);
                    w.Write(jpeg); w.Write(nacp);
                    if (romfsSize > 0) { f.Position = nroSize + romfsOff; Copy(f, o, romfsSize); }
                }
            }
            File.Delete(nro);
            File.Move(tmp, nro);
        }

        /// <summary>Icon currently embedded in an NRO (for checks), or null.</summary>
        public static byte[] GetNroIcon(string nro)
        {
            using (FileStream f = new FileStream(nro, FileMode.Open, FileAccess.Read))
            using (BinaryReader r = new BinaryReader(f))
            {
                f.Position = 0x18;
                long nroSize = r.ReadUInt32();
                if (f.Length < nroSize + 0x38) return null;
                f.Position = nroSize;
                if (r.ReadUInt32() != 0x54455341) return null;
                r.ReadUInt32();
                long off = (long)r.ReadUInt64(), size = (long)r.ReadUInt64();
                f.Position = nroSize + off;
                return r.ReadBytes((int)size);
            }
        }

        static void Copy(Stream from, Stream to, long count)
        {
            byte[] buf = new byte[1 << 20];
            while (count > 0)
            {
                int n = from.Read(buf, 0, (int)Math.Min(buf.Length, count));
                if (n <= 0) throw new EndOfStreamException();
                to.Write(buf, 0, n);
                count -= n;
            }
        }
    }
}
