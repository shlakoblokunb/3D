using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Drawing.Imaging;
using static System.Numerics.Vector3;
using static System.MathF;
using V = System.Numerics.Vector3;

record Input(string file_name);
record Output(string file_name, string format, string image);
record Material(string name, float ambient, float diffuse,
    float specular, float shininess, float roughness, float f0);
record Light(float[] direction);
record Camera(float[] position);
record Scene(Input input, Output output, Material reflection_model,
    Light light, Camera camera);

class Mesh
{
    public List<V> points = new();
    public List<(int,int,int)> faces = new();
    public V[] normals;
    public V center;

    public Mesh(string file)
    {
        using var r = new BinaryReader(File.OpenRead(file));
        double h = r.ReadDouble(), w = r.ReadDouble();
        if (h < 2 || w < 2 || h != Floor((float)h) ||
            w != Floor((float)w) || w*h > int.MaxValue/2 ||
            r.BaseStream.Length != 16 + 8*w*h)
            throw new InvalidDataException("Неверные размеры карты");
        int[,] id = new int[(int)h,(int)w];
        V lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int y=0; y<h; y++)
        for (int x=0; x<w; x++)
        {
            double z = r.ReadDouble();
            if (!float.IsFinite((float)z) || z<0)
                throw new InvalidDataException("Неверная глубина");
            id[y,x] = -1;
            if (z==0) continue;
            V p = new(x-(float)(w-1)/2, (float)(h-1)/2-y, -(float)z);
            id[y,x] = points.Count;
            points.Add(p);
            lo = V.Min(lo,p);
            hi = V.Max(hi,p);
        }
        center = (lo+hi)/2;
        normals = new V[points.Count];
        for (int y=1; y<h; y++)
        for (int x=1; x<w; x++)
        {
            int a=id[y-1,x-1], b=id[y-1,x];
            int c=id[y,x-1], d=id[y,x];
            if (a>=0 && d>=0) { AddFace(a,c,d); AddFace(a,d,b); }
            else { AddFace(a,c,b); AddFace(b,c,d); }
        }
        if (faces.Count==0) throw new InvalidDataException("Нет граней");
        for (int i=0; i<normals.Length; i++)
            if (normals[i]!=Zero) normals[i]=Normalize(normals[i]);
    }

    void AddFace(int a,int b,int c)
    {
        if (a<0 || b<0 || c<0) return;
        faces.Add((a,b,c));
        V n=Cross(points[b]-points[a],points[c]-points[a]);
        normals[a]+=n;
        normals[b]+=n;
        normals[c]+=n;
    }

    public void Export(string file,string fmt)
    {
        using var f=new StreamWriter(file,false,Encoding.ASCII);
        if (fmt=="vrml")
        {
            f.WriteLine("#VRML V2.0 utf8");
            f.WriteLine("Shape { geometry IndexedFaceSet { solid FALSE");
            f.WriteLine("coord Coordinate { point [");
        }
        if (fmt=="ply")
        {
            f.WriteLine("ply\nformat ascii 1.0");
            f.WriteLine($"element vertex {points.Count}");
            f.WriteLine("property float x\nproperty float y\nproperty float z");
            f.WriteLine($"element face {faces.Count}");
            f.WriteLine("property list uchar int vertex_indices\nend_header");
        }
        foreach (V p in points)
            f.WriteLine((fmt=="obj" ? "v " : "") +
                $"{p.X:R} {p.Y:R} {p.Z:R}" + (fmt=="vrml" ? "," : ""));
        if (fmt=="vrml") f.WriteLine("] } coordIndex [");
        foreach (var (a,b,c) in faces)
            f.WriteLine(fmt switch {
                "obj" => $"f {a+1} {b+1} {c+1}",
                "ply" => $"3 {a} {b} {c}",
                _ => $"{a} {b} {c} -1,"
            });
        if (fmt=="vrml") f.WriteLine("] } }");
    }
}

class Renderer(Mesh mesh, Material m, V light)
{
    public static readonly string[] modes =
        ["lambert","blinn_phong","torrance_sparrow"];

    Color Shade(V n,V view,string mode)
    {
        float nl=Math.Clamp(Dot(n,light),0,1);
        float nv=Math.Clamp(Dot(n,view),0,1);
        float matte=m.ambient+m.diffuse*nl, shine=0;
        if (mode!="lambert" && nl>0 && nv>0)
        {
            V half=Normalize(light+view);
            float nh=Math.Clamp(Dot(n,half),0,1);
            float vh=Math.Clamp(Dot(view,half),0.00001f,1);
            if (mode=="blinn_phong")
                shine=m.specular*Pow(nh,m.shininess);
            else if (nh>0.0001f)
            {
                float a2=m.roughness*m.roughness, q=nh*nh;
                float d=Exp((q-1)/(a2*q))/(PI*a2*q*q);
                float f=m.f0+(1-m.f0)*Pow(1-vh,5);
                float g=MathF.Min(1,2*nh*MathF.Min(nl,nv)/vh);
                shine=m.specular*d*f*g/(4*nv);
            }
        }
        int Channel(float tint) =>
            (int)(255*Pow(Math.Clamp(matte*tint+shine,0,1),1/2.2f));
        return Color.FromArgb(Channel(0.42f),Channel(0.68f),Channel(0.92f));
    }

    public Bitmap Draw(V eye,string mode,bool wire=false)
    {
        const int W=720,H=900;
        V front=Normalize(eye-mesh.center);
        V up=Abs(front.Y)>0.999f ? UnitZ : UnitY;
        V right=Normalize(Cross(up,front));
        up=Cross(front,right);
        V Project(V p) {
            V t=p-mesh.center;
            return new(Dot(t,right),-Dot(t,up),Dot(t,front));
        }
        V[] s=mesh.points.Select(Project).ToArray();
        float k=0.92f/MathF.Max(s.Max(p=>Abs(p.X))*2/W,
                                  s.Max(p=>Abs(p.Y))*2/H);
        for (int i=0;i<s.Length;i++)
            s[i]=new(W/2+s[i].X*k,H/2+s[i].Y*k,s[i].Z);
        var bmp=new Bitmap(W,H,PixelFormat.Format24bppRgb);
        using (var g=Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(20,27,39));
        float[] depth=new float[W*H];
        Array.Fill(depth,float.NegativeInfinity);
        foreach (var (i,j,l) in mesh.faces)
        {
            V a=s[i], b=s[j], c=s[l], u=b-a, v=c-a;
            float det=u.X*v.Y-u.Y*v.X;
            if (Abs(det)<1e-7f) continue;
            int x0=(int)Floor(MathF.Min(a.X,MathF.Min(b.X,c.X)));
            int x1=(int)Ceiling(MathF.Max(a.X,MathF.Max(b.X,c.X)));
            int y0=(int)Floor(MathF.Min(a.Y,MathF.Min(b.Y,c.Y)));
            int y1=(int)Ceiling(MathF.Max(a.Y,MathF.Max(b.Y,c.Y)));
            for (int y=y0;y<=y1;y++)
            for (int x=x0;x<=x1;x++)
            {
                float dx=x+0.5f-a.X, dy=y+0.5f-a.Y;
                float t=(dx*v.Y-dy*v.X)/det;
                float r=(dy*u.X-dx*u.Y)/det, q=1-t-r;
                if (q<0 || t<0 || r<0) continue;
                float z=a.Z+t*u.Z+r*v.Z;
                if (z<=depth[y*W+x]) continue;
                depth[y*W+x]=z;
                V[] ns=mesh.normals;
                V n=Normalize(q*ns[i]+t*ns[j]+r*ns[l]);
                Color color=Shade(n,front,mode);
                if (wire && MathF.Min(q,MathF.Min(r,t))<0.09f)
                    color=Color.FromArgb(12,22,33);
                bmp.SetPixel(x,y,color);
            }
        }
        return bmp;
    }
}

class Program
{
    static V Vector(float[] a)
    {
        if (a.Length!=3 || !a.All(float.IsFinite))
            throw new ArgumentException("Нужны три координаты");
        return new(a[0],a[1],a[2]);
    }

    static void Preview(Renderer renderer,Mesh mesh,V eye,string mode)
    {
        using var form=new Form { ClientSize=new Size(640,800),
            KeyPreview=true, StartPosition=FormStartPosition.CenterScreen };
        var box=new PictureBox { Dock=DockStyle.Fill,
            SizeMode=PictureBoxSizeMode.Zoom, BackColor=Color.Black };
        form.Controls.Add(box);
        bool wire=false;
        float angle=0;
        void RefreshView()
        {
            V pos=mesh.center+Transform(eye-mesh.center,
                Matrix4x4.CreateRotationY(angle));
            box.Image?.Dispose();
            box.Image=renderer.Draw(pos,mode,wire);
            form.Text=$"{mode}  |  1–3: модель   A/D: поворот   W: сетка   R: сброс";
        }
        form.KeyDown+=(_,e)=>{
            switch (e.KeyCode)
            {
                case Keys.D1: case Keys.D2: case Keys.D3:
                    mode=Renderer.modes[e.KeyValue-49]; break;
                case Keys.A: angle-=PI/18; break;
                case Keys.D: angle+=PI/18; break;
                case Keys.W: wire=!wire; break;
                case Keys.R: angle=0; wire=false; break;
                default: return;
            }
            RefreshView();
        };
        RefreshView();
        Application.Run(form);
        box.Image?.Dispose();
    }

    [STAThread]
    static int Main(string[] args)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        try
        {
            string config=args.FirstOrDefault(a=>!a.StartsWith("--")) ??
                (File.Exists("config.json") ? "config.json" :
                Path.Combine(AppContext.BaseDirectory,"config.json"));
            config=Path.GetFullPath(config);
            Directory.SetCurrentDirectory(Path.GetDirectoryName(config));
            var scene=JsonSerializer.Deserialize<Scene>(File.ReadAllText(config),
                new JsonSerializerOptions { RespectRequiredConstructorParameters=true });
            var m=scene.reflection_model;
            var o=scene.output;
            string fmt=o.format.TrimStart('.').ToLowerInvariant();
            if (fmt is not ("obj" or "ply" or "vrml") ||
                !o.image.EndsWith(".bmp",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Нужны obj, ply или vrml и файл BMP");
            if (!Renderer.modes.Contains(m.name) || m.shininess<=0 ||
                m.roughness is <0.01f or >1 || m.f0 is <0 or >1 ||
                m.ambient<0 || m.diffuse<0 || m.specular<0)
                throw new ArgumentException("Проверьте reflection_model");
            V eye=Vector(scene.camera.position);
            V light=Vector(scene.light.direction);
            var mesh=new Mesh(scene.input.file_name);
            if (eye==mesh.center || light==Zero)
                throw new ArgumentException("Не задано направление");
            var renderer=new Renderer(mesh,m,Normalize(light));
            string file=Path.ChangeExtension(o.file_name,fmt);
            string dir=Path.GetDirectoryName(Path.GetFullPath(o.image));
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
            mesh.Export(file,fmt);
            Console.WriteLine($"{mesh.points.Count} vertices, {mesh.faces.Count} faces");
            using var bmp=renderer.Draw(eye,m.name);
            bmp.Save(o.image,ImageFormat.Bmp);
            if (args.Contains("--all"))
            {
                foreach (string name in Renderer.modes)
                {
                    using var pic=renderer.Draw(eye,name);
                    pic.Save(Path.Combine(dir,name+".bmp"),ImageFormat.Bmp);
                }
                V side=mesh.center+Transform(eye-mesh.center,
                    Matrix4x4.CreateRotationY(PI/3));
                using var check=renderer.Draw(side,"lambert",true);
                check.Save(Path.Combine(dir,"mesh.bmp"),ImageFormat.Bmp);
            }
            if (!args.Contains("--batch")) Preview(renderer,mesh,eye,m.name);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
