// SMAPI-NX Mod Loader: homebrew app for the INSTALLED Switch version of Stardew Valley (0100E65002BB8000).
//
// Reads SMAPI-style mod folders from the SD card, applies Content Patcher packs to the game's own assets (read from
// the installed game's romfs) and writes the result to Atmosphere's LayeredFS folder, so the normal game loads the
// modded assets on its next start. The Switch version is native code (no .NET), so C# (SMAPI) mods cannot run; they
// are listed as unsupported.
//
// Supported Content Patcher subset (same as tools/nxpack): Load (PNG), EditImage (Replace/Overlay), Include, Enabled,
// When on config tokens / HasMod, ConfigSchema + config.json tokens, {{Target}}, {{TargetPathOnly}},
// {{TargetWithoutPath}}. Everything else is reported in the log, nothing is skipped silently.

#include <switch.h>
#include <dirent.h>
#include <sys/stat.h>
#include <unistd.h>

#include <algorithm>
#include <cerrno>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <ctime>
#include <functional>
#include <map>
#include <memory>
#include <set>
#include <stdexcept>
#include <string>
#include <vector>

#include "json.hpp"
#include "xnb.h"

#define STBI_ONLY_PNG
#define STB_IMAGE_IMPLEMENTATION
#include "stb_image.h"

using json = nlohmann::json;
using std::string;

static const u64 TITLE_ID = 0x0100E65002BB8000ULL;
static const char *MODS_DIR = "sdmc:/switch/stardew-mod-loader/Mods";
static const char *FALLBACK_ROMFS = "sdmc:/switch/stardew-mod-loader/romfs";  // optional dumped romfs
static const char *MANIFEST = "sdmc:/switch/stardew-mod-loader/installed.txt";
static const char *LOG_PATH = "sdmc:/switch/stardew-mod-loader/log.txt";
static const char *OUT_ROMFS = "sdmc:/atmosphere/contents/0100E65002BB8000/romfs";
static const char *VERSION = "1.0.0";

// ---------------------------------------------------------------- log / console
static FILE *g_log;
static int g_warnings;

static void out(const char *lvl, bool screen, const char *fmt, ...)
{
    char buf[1024];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof buf, fmt, ap);
    va_end(ap);
    if (g_log)
    {
        time_t t = time(nullptr);
        struct tm *tm = localtime(&t);
        fprintf(g_log, "[%02d:%02d:%02d %-5s] %s\n", tm->tm_hour, tm->tm_min, tm->tm_sec, lvl, buf);
        fflush(g_log);
    }
    if (screen)
    {
        printf("%s\n", buf);
        consoleUpdate(nullptr);
    }
}
#define LOGI(...) out("INFO", true, __VA_ARGS__)
#define LOGT(...) out("TRACE", false, __VA_ARGS__)
#define LOGW(...) (g_warnings++, out("WARN", false, __VA_ARGS__))

// Log every C++ throw (linked with -Wl,--wrap=__cxa_throw): which exception and from where.
#include <typeinfo>
extern "C" void __real___cxa_throw(void *obj, std::type_info *tinfo, void (*dest)(void *));
extern "C" void __wrap___cxa_throw(void *obj, std::type_info *tinfo, void (*dest)(void *))
{
    out("THROW", true, "C++ exception %s thrown from %p", tinfo ? tinfo->name() : "?", __builtin_return_address(0));
    __real___cxa_throw(obj, tinfo, dest);
}

// ---------------------------------------------------------------- file helpers
static bool isDir(const string &p) { struct stat st; return stat(p.c_str(), &st) == 0 && S_ISDIR(st.st_mode); }
static bool isFile(const string &p) { struct stat st; return stat(p.c_str(), &st) == 0 && S_ISREG(st.st_mode); }

static std::vector<string> listDir(const string &p, bool dirs)
{
    std::vector<string> r;
    DIR *d = opendir(p.c_str());
    if (!d) return r;
    while (struct dirent *e = readdir(d))
    {
        string n = e->d_name;
        if (n == "." || n == "..") continue;
        if (isDir(p + "/" + n) == dirs) r.push_back(n);
    }
    closedir(d);
    std::sort(r.begin(), r.end());
    return r;
}

static bool readFile(const string &p, std::vector<u8> &data)
{
    FILE *f = fopen(p.c_str(), "rb");
    if (!f) return false;
    fseek(f, 0, SEEK_END);
    long n = ftell(f);
    fseek(f, 0, SEEK_SET);
    data.resize(n);
    bool ok = fread(data.data(), 1, n, f) == (size_t)n;
    fclose(f);
    return ok;
}

static void mkdirs(const string &p)
{
    for (size_t i = string("sdmc:/").size(); i <= p.size(); i++)
        if (i == p.size() || p[i] == '/')
            mkdir(p.substr(0, i).c_str(), 0777);
}

static string lower(string s) { for (auto &c : s) c = tolower((unsigned char)c); return s; }
static string trim(const string &s)
{
    size_t a = s.find_first_not_of(" \t\r\n"), b = s.find_last_not_of(" \t\r\n");
    return a == string::npos ? "" : s.substr(a, b - a + 1);
}
static std::vector<string> split(const string &s, char c)
{
    std::vector<string> r;
    size_t st = 0;
    for (size_t i = 0; i <= s.size(); i++)
        if (i == s.size() || s[i] == c) { r.push_back(s.substr(st, i - st)); st = i + 1; }
    return r;
}

// ---------------------------------------------------------------- lenient JSON (Newtonsoft style)
static string stripJson(const string &t)
{
    string o;
    size_t i = 0, n = t.size();
    if (n >= 3 && (u8)t[0] == 0xEF && (u8)t[1] == 0xBB && (u8)t[2] == 0xBF) i = 3;
    while (i < n)
    {
        char c = t[i];
        if (c == '"')
        {
            size_t j = i + 1;
            while (j < n && t[j] != '"') j += t[j] == '\\' ? 2 : 1;
            o.append(t, i, j + 1 - i);
            i = j + 1;
        }
        else if (t.compare(i, 2, "//") == 0) { size_t j = t.find('\n', i); i = j == string::npos ? n : j; }
        else if (t.compare(i, 2, "/*") == 0) { size_t j = t.find("*/", i + 2); i = j == string::npos ? n : j + 2; }
        else { o += c; i++; }
    }
    // trailing commas
    string r;
    for (size_t k = 0; k < o.size(); k++)
    {
        if (o[k] == ',')
        {
            size_t j = k + 1;
            while (j < o.size() && isspace((unsigned char)o[j])) j++;
            if (j < o.size() && (o[j] == '}' || o[j] == ']')) continue;
        }
        if (o[k] == '"')  // copy strings verbatim
        {
            size_t j = k + 1;
            while (j < o.size() && o[j] != '"') j += o[j] == '\\' ? 2 : 1;
            r.append(o, k, j + 1 - k);
            k = j;
            continue;
        }
        r += o[k];
    }
    return r;
}

// No C++ exceptions are thrown anywhere in this app: newer libgcc unwinders probe CPU features (GCS) that some
// emulators don't handle, so every error is returned as bool + message instead.
#define FAIL(msg) do { err = (msg); return false; } while (0)

static bool loadJson(const string &path, json &out, string &err)
{
    std::vector<u8> d;
    if (!readFile(path, d)) FAIL("cannot read " + path);
    out = json::parse(stripJson(string(d.begin(), d.end())), nullptr, false);
    if (out.is_discarded()) FAIL("invalid JSON in " + path);
    return true;
}

static const json *ci(const json &o, const char *key)
{
    if (!o.is_object()) return nullptr;
    string k = lower(key);
    for (auto it = o.begin(); it != o.end(); ++it)
        if (lower(it.key()) == k) return &it.value();
    return nullptr;
}
static string jsonText(const json &v)
{
    if (v.is_null()) return "";
    if (v.is_string()) return v.get<string>();
    if (v.is_boolean()) return v.get<bool>() ? "true" : "false";
    return v.dump();
}
static string ciStr(const json &o, const char *key, const string &def = "")
{
    const json *v = ci(o, key);
    return !v || v->is_null() ? def : jsonText(*v);
}

// ---------------------------------------------------------------- mods
struct Mod
{
    string dir, rel, id, name, version, kind;  // kind: cp, csharp, cp-dll, other, invalid
    json manifest;
};

static void discover(const string &dir, const string &rel, std::vector<Mod> &mods)
{
    if (isFile(dir + "/manifest.json"))
    {
        Mod m;
        m.dir = dir;
        m.rel = rel;
        string err;
        if (!loadJson(dir + "/manifest.json", m.manifest, err) || !m.manifest.is_object())
        {
            m.name = rel;
            m.kind = "invalid";
            LOGW("%s: invalid manifest.json: %s", rel.c_str(), err.c_str());
        }
        else
        {
            m.id = ciStr(m.manifest, "UniqueID", rel);
            m.name = ciStr(m.manifest, "Name", rel);
            m.version = ciStr(m.manifest, "Version", "?");
            const json *cpf = ci(m.manifest, "ContentPackFor");
            if (lower(m.id) == "pathoschild.contentpatcher") m.kind = "cp-dll";
            else if (!ciStr(m.manifest, "EntryDll").empty()) m.kind = "csharp";
            else if (cpf && lower(ciStr(*cpf, "UniqueID")) == "pathoschild.contentpatcher") m.kind = "cp";
            else m.kind = "other";
        }
        mods.push_back(m);
        return;
    }
    for (auto &d : listDir(dir, true))
        if (d[0] != '.') discover(dir + "/" + d, rel.empty() ? d : rel + "/" + d, mods);
}

// ---------------------------------------------------------------- game content
static string g_gameRoot;  // "game:/" (installed title) or the dumped romfs folder + "/"

// Resolve an asset name ("Portraits/Abigail") case-insensitively against the game's Content folder.
static bool resolveAsset(const string &asset, string &real)
{
    string cur = g_gameRoot + "Content";
    string relOut;
    auto parts = split(asset, '/');
    for (size_t i = 0; i < parts.size(); i++)
    {
        bool last = i + 1 == parts.size();
        string want = lower(last ? parts[i] + ".xnb" : parts[i]);
        string found;
        for (auto &n : listDir(cur, !last))
            if (lower(n) == want) { found = n; break; }
        if (found.empty()) return false;
        cur += "/" + found;
        relOut += (relOut.empty() ? "" : "/") + (last ? found.substr(0, found.size() - 4) : found);
    }
    real = relOut;
    return true;
}

struct Ctx
{
    std::set<string> installed;               // lower-case mod ids
    std::map<string, string> loadedBy;        // real asset -> mod id
    std::map<string, xnb::Texture> textures;  // real asset -> current texture
};

static string normAsset(string a)
{
    a = trim(a);
    std::replace(a.begin(), a.end(), '\\', '/');
    if (a.size() > 4 && lower(a.substr(a.size() - 4)) == ".xnb") a.resize(a.size() - 4);
    return a;
}

static bool subst(const string &text, const std::map<string, string> &tokens, string &r, string &err)
{
    r.clear();
    size_t i = 0;
    while (i < text.size())
    {
        size_t a = text.find("{{", i);
        if (a == string::npos) { r += text.substr(i); break; }
        size_t b = text.find("}}", a);
        if (b == string::npos) { r += text.substr(i); break; }
        r += text.substr(i, a - i);
        string key = lower(trim(text.substr(a + 2, b - a - 2)));
        auto it = tokens.find(key);
        if (it == tokens.end()) FAIL("token '{{" + key + "}}' is dynamic or unknown");
        r += it->second;
        i = b + 2;
    }
    return true;
}

static bool when(const json *cond, const std::map<string, string> &tokens, Ctx &ctx, bool &pass, string &err)
{
    pass = true;
    if (!cond || !cond->is_object()) return true;
    for (auto it = cond->begin(); it != cond->end(); ++it)
    {
        string k = lower(trim(it.key()));
        if (k.find('|') != string::npos || k.find("{{") != string::npos)
            FAIL("When condition '" + it.key() + "' is not supported");
        string want;
        if (!subst(jsonText(it.value()), tokens, want, err)) return false;
        std::set<string> allowed;
        for (auto &v : split(want, ',')) allowed.insert(lower(trim(v)));
        if (k == "hasmod")
        {
            bool any = false;
            for (auto &x : allowed) any |= ctx.installed.count(x) > 0;
            if (!any) { pass = false; return true; }
        }
        else if (tokens.count(k))
        {
            if (!allowed.count(lower(tokens.at(k)))) { pass = false; return true; }
        }
        else
            FAIL("When condition '" + it.key() + "' depends on game state (needs the game running)");
    }
    return true;
}

static bool pngTexture(const string &path, xnb::Texture &t, string &err)
{
    int w, h, ch;
    unsigned char *px = stbi_load(path.c_str(), &w, &h, &ch, 4);
    if (!px) FAIL("cannot read PNG " + path + ": " + stbi_failure_reason());
    t.width = w;
    t.height = h;
    t.rgba.resize((size_t)w * h * 4);
    for (size_t i = 0; i < (size_t)w * h; i++)  // premultiply like the content pipeline
    {
        unsigned al = px[i * 4 + 3];
        for (int c = 0; c < 3; c++) t.rgba[i * 4 + c] = (u8)((px[i * 4 + c] * al + 127) / 255);
        t.rgba[i * 4 + 3] = (u8)al;
    }
    stbi_image_free(px);
    return true;
}

static xnb::Texture *baseTexture(Ctx &ctx, const string &asset, string &err)
{
    auto it = ctx.textures.find(asset);
    if (it != ctx.textures.end()) return &it->second;
    std::vector<u8> data;
    if (!readFile(g_gameRoot + "Content/" + asset + ".xnb", data)) { err = "cannot read game asset " + asset; return nullptr; }
    xnb::Texture t;
    string e2;
    if (!xnb::readTexture(data, t, e2)) { err = "game asset " + asset + ": " + e2; return nullptr; }
    return &(ctx.textures[asset] = std::move(t));
}

static bool area(const json *a, int &x, int &y, int &w, int &h)
{
    if (!a || !a->is_object()) return false;
    auto num = [&](const char *k) {
        const json *v = ci(*a, k);
        if (v && v->is_number()) return v->get<int>();
        return v && v->is_string() ? atoi(v->get<string>().c_str()) : 0;
    };
    x = num("X"); y = num("Y"); w = num("Width"); h = num("Height");
    return true;
}

static bool editImage(xnb::Texture &dst, const xnb::Texture &src, const json *fromA, const json *toA, const string &mode, string &err)
{
    int fx = 0, fy = 0, fw = src.width, fh = src.height;
    area(fromA, fx, fy, fw, fh);
    int tx = 0, ty = 0, tw = fw, th = fh;
    area(toA, tx, ty, tw, th);
    if (fw != tw || fh != th) FAIL("FromArea size differs from ToArea size");
    if (fx < 0 || fy < 0 || fx + fw > src.width || fy + fh > src.height) FAIL("FromArea is outside the source image");
    if (tx < 0 || ty < 0) FAIL("negative ToArea");
    bool overlay = mode == "overlay";
    if (!overlay && mode != "replace") FAIL("PatchMode '" + mode + "' is not supported");
    int nw = std::max(dst.width, tx + tw), nh = std::max(dst.height, ty + th);
    if (nw != dst.width || nh != dst.height)  // CP extends the image when ToArea is outside it
    {
        std::vector<u8> g((size_t)nw * nh * 4, 0);
        for (int y = 0; y < dst.height; y++) memcpy(&g[(size_t)y * nw * 4], &dst.rgba[(size_t)y * dst.width * 4], dst.width * 4);
        dst.rgba.swap(g);
        dst.width = nw;
        dst.height = nh;
    }
    for (int y = 0; y < fh; y++)
        for (int x = 0; x < fw; x++)
        {
            const u8 *s = &src.rgba[((size_t)(fy + y) * src.width + fx + x) * 4];
            u8 *d = &dst.rgba[((size_t)(ty + y) * dst.width + tx + x) * 4];
            if (!overlay) memcpy(d, s, 4);
            else
                for (int c = 0; c < 4; c++) d[c] = (u8)std::min(255u, s[c] + (d[c] * (255u - s[3]) + 127) / 255);
        }
    return true;
}

// Apply one Load/EditImage patch to one target.
static bool applyTarget(const Mod &m, Ctx &ctx, const json &patch, const string &action, const string &label,
                        const string &rawTarget, const std::map<string, string> &tokens, string &err)
{
    string tgt;
    if (!subst(normAsset(rawTarget), tokens, tgt, err)) return false;
    tgt = normAsset(tgt);
    auto t2 = tokens;
    size_t sl = tgt.rfind('/');
    t2["target"] = tgt;
    t2["targetpathonly"] = sl == string::npos ? "" : tgt.substr(0, sl);
    t2["targetwithoutpath"] = sl == string::npos ? tgt : tgt.substr(sl + 1);
    string real;
    if (!resolveAsset(tgt, real)) FAIL("asset '" + tgt + "' does not exist in the Switch game");
    string from;
    if (!subst(ciStr(patch, "FromFile"), t2, from, err)) return false;
    std::replace(from.begin(), from.end(), '\\', '/');
    if (from.size() < 4 || lower(from.substr(from.size() - 4)) != ".png")
        FAIL("FromFile '" + from + "' (only .png images are supported yet)");
    string fromPath = m.dir + "/" + from;
    if (!isFile(fromPath)) FAIL("FromFile not found: " + from);
    xnb::Texture src;
    if (!pngTexture(fromPath, src, err)) return false;
    xnb::Texture *base = baseTexture(ctx, real, err);
    if (!base) return false;
    if (action == "load")
    {
        if (ctx.loadedBy.count(real))
        {
            LOGW("%s: %s conflicts: '%s' already loaded by %s; ignored", m.id.c_str(), label.c_str(), real.c_str(), ctx.loadedBy[real].c_str());
            return true;
        }
        ctx.loadedBy[real] = m.id;
        *base = std::move(src);
    }
    else if (!editImage(*base, src, ci(patch, "FromArea"), ci(patch, "ToArea"), lower(ciStr(patch, "PatchMode", "Replace")), err))
        return false;
    LOGT("%s: %s %s -> %s", m.id.c_str(), label.c_str(), action.c_str(), real.c_str());
    return true;
}

static void runChanges(const Mod &m, Ctx &ctx, const json *changes, const string &prefix,
                       const std::map<string, string> &tokens, int &ok, int &bad)
{
    if (!changes || !changes->is_array()) return;
    int idx = 0;
    for (auto &patch : *changes)
    {
        string label = prefix + ciStr(patch, "LogName", "#" + std::to_string(idx++));
        string action = lower(ciStr(patch, "Action"));
        string err, enabled;
        bool pass = true;
        if (!subst(ciStr(patch, "Enabled", "true"), tokens, enabled, err) || !when(ci(patch, "When"), tokens, ctx, pass, err))
        {
            bad++;
            LOGW("%s: patch %s NOT applied: %s", m.id.c_str(), label.c_str(), err.c_str());
            continue;
        }
        if (lower(enabled) != "true" || !pass)
        {
            LOGT("%s: patch %s skipped (conditions not met)", m.id.c_str(), label.c_str());
            continue;
        }
        if (action == "include")
        {
            string files;
            if (!subst(ciStr(patch, "FromFile"), tokens, files, err)) { bad++; LOGW("%s: patch %s NOT applied: %s", m.id.c_str(), label.c_str(), err.c_str()); continue; }
            for (auto &f : split(files, ','))
            {
                json inc;
                if (!loadJson(m.dir + "/" + trim(f), inc, err)) { bad++; LOGW("%s: include %s: %s", m.id.c_str(), label.c_str(), err.c_str()); continue; }
                runChanges(m, ctx, ci(inc, "Changes"), label + ">", tokens, ok, bad);
            }
            continue;
        }
        if (action != "load" && action != "editimage")
        {
            bad++;
            LOGW("%s: patch %s NOT applied: Action '%s' is not supported yet", m.id.c_str(), label.c_str(), ciStr(patch, "Action").c_str());
            continue;
        }
        for (auto &rawT : split(ciStr(patch, "Target"), ','))
        {
            if (trim(rawT).empty()) continue;
            if (applyTarget(m, ctx, patch, action, label, rawT, tokens, err)) ok++;
            else { bad++; LOGW("%s: patch %s NOT applied: %s", m.id.c_str(), label.c_str(), err.c_str()); }
        }
    }
}

static void applyPack(const Mod &m, Ctx &ctx, int &ok, int &bad)
{
    json content;
    string err;
    if (!loadJson(m.dir + "/content.json", content, err)) { bad++; LOGW("%s: %s", m.id.c_str(), err.c_str()); return; }
    std::map<string, string> tokens;
    if (const json *schema = ci(content, "ConfigSchema"))
        if (schema->is_object())
            for (auto it = schema->begin(); it != schema->end(); ++it)
                tokens[lower(it.key())] = trim(ciStr(it.value(), "Default"));
    json cfg;
    if (isFile(m.dir + "/config.json") && loadJson(m.dir + "/config.json", cfg, err) && cfg.is_object())
        for (auto it = cfg.begin(); it != cfg.end(); ++it)
            tokens[lower(it.key())] = trim(jsonText(it.value()));
    runChanges(m, ctx, ci(content, "Changes"), "", tokens, ok, bad);
}

// ---------------------------------------------------------------- install / uninstall
static int uninstall()
{
    std::vector<u8> d;
    if (!readFile(MANIFEST, d)) return 0;
    int n = 0;
    std::set<string> dirs;
    for (auto &line : split(string(d.begin(), d.end()), '\n'))
    {
        string rel = trim(line);
        if (rel.empty() || rel.find("..") != string::npos) continue;
        string p = string(OUT_ROMFS) + "/" + rel;
        if (unlink(p.c_str()) == 0) n++;
        for (size_t s = rel.rfind('/'); s != string::npos && s > 0; s = rel.rfind('/', s - 1)) dirs.insert(rel.substr(0, s));
    }
    // remove now-empty folders, deepest first
    std::vector<string> ds(dirs.begin(), dirs.end());
    std::sort(ds.begin(), ds.end(), [](const string &a, const string &b) { return a.size() > b.size(); });
    for (auto &x : ds) rmdir((string(OUT_ROMFS) + "/" + x).c_str());
    rmdir(OUT_ROMFS);
    rmdir("sdmc:/atmosphere/contents/0100E65002BB8000");
    unlink(MANIFEST);
    return n;
}

static bool g_mounted;

static bool mountGame()
{
    g_mounted = false;
    // A dumped romfs on the SD card wins: it is an explicit choice (and emulators such as Ryujinx don't implement
    // OpenDataStorageByProgramId).
    struct stat st;
    int sr = stat((string(FALLBACK_ROMFS) + "/Content").c_str(), &st);
    LOGT("fallback romfs stat=%d errno=%d mode=%x", sr, sr ? errno : 0, sr ? 0 : st.st_mode);
    if (isDir(string(FALLBACK_ROMFS) + "/Content") || (sr == 0 && S_ISDIR(st.st_mode)) || !listDir(string(FALLBACK_ROMFS) + "/Content", true).empty())
    {
        g_gameRoot = string(FALLBACK_ROMFS) + "/";
        LOGI("Game assets: dumped romfs on the SD card (%s).", FALLBACK_ROMFS);
        return true;
    }
    Result rc = romfsMountDataStorageFromProgram(TITLE_ID, "game");
    if (R_SUCCEEDED(rc) && isDir("game:/Content"))
    {
        g_gameRoot = "game:/";
        g_mounted = true;
        LOGI("Game assets: installed Stardew Valley (%016lX).", TITLE_ID);
        return true;
    }
    if (R_SUCCEEDED(rc)) romfsUnmount("game");
    LOGI("ERROR: cannot read the installed Stardew Valley (0x%x).", rc);
    LOGI("Is the game installed? Alternatively put a romfs dump at %s.", FALLBACK_ROMFS);
    return false;
}

static void install(std::vector<Mod> &mods)
{
    g_warnings = 0;
    int removed = uninstall();
    if (removed) LOGI("Removed %d previously installed file(s).", removed);
    if (!mountGame()) return;

    Ctx ctx;
    ctx.installed.insert("pathoschild.contentpatcher");  // emulated by this loader
    for (auto &m : mods) ctx.installed.insert(lower(m.id));

    // dependency order (SMAPI rules: required dependencies + ContentPackFor first)
    std::map<string, Mod *> byId;
    for (auto &m : mods) byId[lower(m.id)] = &m;
    std::vector<Mod *> order;
    std::set<string> done, visiting;
    std::function<void(Mod *)> visit = [&](Mod *m) {
        string id = lower(m->id);
        if (done.count(id) || visiting.count(id)) return;
        visiting.insert(id);
        if (const json *deps = ci(m->manifest, "Dependencies"))
            for (auto &d : *deps)
            {
                auto it = byId.find(lower(ciStr(d, "UniqueID")));
                if (it != byId.end()) visit(it->second);
            }
        visiting.erase(id);
        done.insert(id);
        order.push_back(m);
    };
    for (auto &m : mods) visit(&m);

    int packs = 0, okTotal = 0, badTotal = 0;
    for (Mod *m : order)
    {
        if (m->kind != "cp") continue;
        std::vector<string> missing;
        if (const json *deps = ci(m->manifest, "Dependencies"))
            for (auto &d : *deps)
                if (lower(ciStr(d, "IsRequired", "true")) != "false" && !ctx.installed.count(lower(ciStr(d, "UniqueID"))))
                    missing.push_back(ciStr(d, "UniqueID"));
        if (!missing.empty())
        {
            LOGI("  %s: skipped, missing %s", m->name.c_str(), missing[0].c_str());
            g_warnings++;
            continue;
        }
        int ok = 0, bad = 0;
        applyPack(*m, ctx, ok, bad);
        packs++;
        okTotal += ok;
        badTotal += bad;
        LOGI("  %-40.40s %3d applied, %3d not supported", m->name.c_str(), ok, bad);
    }

    // write LayeredFS files + manifest
    string manifest;
    int written = 0;
    for (auto &kv : ctx.textures)
    {
        string rel = "Content/" + kv.first + ".xnb";
        string path = string(OUT_ROMFS) + "/" + rel;
        mkdirs(path.substr(0, path.rfind('/')));
        std::vector<u8> data = xnb::writeTexture(kv.second);
        FILE *f = fopen(path.c_str(), "wb");
        if (!f || fwrite(data.data(), 1, data.size(), f) != data.size())
        {
            LOGI("ERROR: cannot write %s", path.c_str());
            if (f) fclose(f);
            continue;
        }
        fclose(f);
        manifest += rel + "\n";
        written++;
    }
    if (FILE *f = fopen(MANIFEST, "w")) { fputs(manifest.c_str(), f); fclose(f); }
    if (g_mounted) romfsUnmount("game");
    LOGI("");
    LOGI("Done: %d content pack(s), %d patch(es) applied, %d not supported, %d file(s) written.", packs, okTotal, badTotal, written);
    LOGI("Details: %s", LOG_PATH);
    LOGI("Now start Stardew Valley normally (Atmosphere loads the mods).");
}

// ---------------------------------------------------------------- UI
int main(int argc, char **argv)
{
    consoleInit(nullptr);
    padConfigureInput(1, HidNpadStyleSet_NpadStandard);
    PadState pad;
    padInitializeDefault(&pad);

    mkdirs(MODS_DIR);
    g_log = fopen(LOG_PATH, "w");
    printf("\x1b[1mSMAPI-NX Mod Loader %s\x1b[0m - for the installed Stardew Valley\n", VERSION);
    printf("Mods folder: %s\n\n", MODS_DIR);
    LOGT("SMAPI-NX Mod Loader %s", VERSION);

    std::vector<Mod> mods;
    discover(MODS_DIR, "", mods);
    int cp = 0, cs = 0;
    for (auto &m : mods)
    {
        const char *what = m.kind == "cp" ? "\x1b[32mcontent pack\x1b[0m"
                           : m.kind == "cp-dll" ? "Content Patcher (built in)"
                           : m.kind == "csharp" ? "\x1b[31mC# mod: not possible\x1b[0m"
                           : m.kind == "invalid" ? "\x1b[31minvalid manifest\x1b[0m"
                                                 : "\x1b[33mnot a Content Patcher pack\x1b[0m";
        printf(" %-46.46s %s\n", m.name.c_str(), what);
        LOGT("mod %s (%s) %s: %s", m.name.c_str(), m.id.c_str(), m.version.c_str(), m.kind.c_str());
        cp += m.kind == "cp";
        cs += m.kind == "csharp";
    }
    if (mods.empty()) printf(" (no mods found - copy mod folders to the Mods folder above)\n");
    printf("\n%d content pack(s), %d C# mod(s) (skipped)\n\n", cp, cs);
    printf("\x1b[1mA\x1b[0m install mods   \x1b[1mX\x1b[0m remove installed mods   \x1b[1m+\x1b[0m exit\n\n");
    consoleUpdate(nullptr);

    while (appletMainLoop())
    {
        padUpdate(&pad);
        u64 k = padGetButtonsDown(&pad);
        if (k & HidNpadButton_Plus) break;
        if (k & HidNpadButton_A)
        {
            LOGI("Installing...");
            install(mods);
            printf("\nA install again   X remove   + exit\n");
        }
        if (k & HidNpadButton_X)
        {
            int n = uninstall();
            LOGI("Removed %d file(s). The game is unmodded again.", n);
        }
        consoleUpdate(nullptr);
    }
    if (g_log) fclose(g_log);
    consoleExit(nullptr);
    return 0;
}
