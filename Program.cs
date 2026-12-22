using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;
using System.Runtime.InteropServices;

class Mesh
{
    public List<double> xyz = new List<double>();
    public List<int> faces = new List<int>();
    public double min = double.MaxValue, max = 0, radius;

    public void Read(string path)
    {
        using (var r = new BinaryReader(File.OpenRead(path)))
        {
            if (r.BaseStream.Length < 16) throw new InvalidDataException();
            double h = r.ReadDouble(), w = r.ReadDouble();
            if (!(h >= 2 && w >= 2 && h == Math.Floor(h) &&
                  w == Math.Floor(w) && h*w <= int.MaxValue/6 &&
                  r.BaseStream.Length == 16 + 8*h*w))
                throw new InvalidDataException("Ошибка размера карты.");
            int rows = (int)h, cols = (int)w;
            int[,] ids = new int[rows,cols];
            for (int y=0; y<rows; y++)
            for (int x=0; x<cols; x++)
            {
                double z = r.ReadDouble();
                if (!(z >= 0 && z <= float.MaxValue))
                    throw new InvalidDataException("Ошибка глубины.");
                ids[y,x] = -1;
                if (z == 0) continue;
                ids[y,x] = xyz.Count/3;
                xyz.Add(x-(w-1)/2);
                xyz.Add((h-1)/2-y);
                xyz.Add(-z);
                min = Math.Min(min,z);
                max = Math.Max(max,z);
            }
            for (int y=1; y<rows; y++)
            for (int x=1; x<cols; x++)
            {
                int a=ids[y-1,x-1], b=ids[y-1,x];
                int c=ids[y,x-1], e=ids[y,x];
                if (a>=0 && e>=0)
                {
                    Triangle(a,c,e);
                    Triangle(a,e,b);
                }
                else
                {
                    Triangle(a,c,b);
                    Triangle(b,c,e);
                }
            }
            if (faces.Count==0)
                throw new InvalidDataException("Нет треугольников.");
            radius = 0.5*Math.Sqrt(w*w+h*h+(max-min)*(max-min));
        }
    }

    void Triangle(int a, int b, int c)
    {
        if (a<0 || b<0 || c<0) return;
        faces.Add(a);
        faces.Add(b);
        faces.Add(c);
    }

    public void Export(string path)
    {
        using (var f = new StreamWriter(path,false,System.Text.Encoding.ASCII))
        {
            f.WriteLine("#VRML V2.0 utf8");
            f.WriteLine("Shape { geometry IndexedFaceSet { solid FALSE");
            f.WriteLine("coord Coordinate { point [");
            for (int i=0; i<xyz.Count; i+=3)
                f.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0:G17} {1:G17} {2:G17},",xyz[i],xyz[i+1],xyz[i+2]));
            f.WriteLine("] } coordIndex [");
            for (int i=0; i<faces.Count; i+=3)
                f.WriteLine("{0} {1} {2} -1,",faces[i],faces[i+1],faces[i+2]);
            f.WriteLine("] } }");
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool batch = Array.IndexOf(args,"--export")>=0;
        try
        {
            string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                       "DepthMap_2.dat");
            foreach (string arg in args)
                if (arg!="--export") file=Path.GetFullPath(arg);
            if (!Path.GetExtension(file).Equals(".dat",
                    StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Выберите файл .dat");
            Mesh mesh = new Mesh();
            mesh.Read(file);
            mesh.Export(Path.ChangeExtension(file,".vrml"));
            Console.WriteLine("Vertices: {0}, triangles: {1}",
                              mesh.xyz.Count/3,mesh.faces.Count/3);
            if (!batch) Application.Run(new Viewer(mesh));
            return 0;
        }
        catch (Exception ex)
        {
            if (batch) Console.Error.WriteLine(ex.Message);
            else MessageBox.Show(ex.Message,"Ошибка");
            return 1;
        }
    }
}

class Viewer : Form
{
    const string GL="opengl32.dll";
    IntPtr dc,rc;
    Mesh mesh;
    double[] points,colors;
    int[] indices;
    float pitch,yaw;
    double zoom=1;
    int px,py;
    bool wire;

    public Viewer(Mesh m)
    {
        mesh=m;
        points=m.xyz.ToArray();
        indices=m.faces.ToArray();
        colors=new double[points.Length];
        for (int i=0; i<points.Length; i+=3)
        {
            double t=(-points[i+2]-m.min)/Math.Max(1e-12,m.max-m.min);
            colors[i]=1-0.85*t;
            colors[i+1]=0.82-0.42*t;
            colors[i+2]=0.25+0.65*t;
        }
        Width=1000;
        Height=760;
        Text="OpenGL меш";
        SetStyle(ControlStyles.Opaque,true);
        MouseDown += (s,e) => { px=e.X; py=e.Y; };
        MouseMove += (s,e) => {
            if (e.Button!=MouseButtons.Left) return;
            yaw+=(e.X-px)*0.5f;
            pitch+=(e.Y-py)*0.5f;
            px=e.X; py=e.Y;
            Invalidate();
        };
        MouseWheel += (s,e) => {
            zoom=Math.Min(30,Math.Max(0.1,zoom*Math.Pow(1.12,e.Delta/120.0)));
            Invalidate();
        };
        KeyDown += (s,e) => {
            if (e.KeyCode==Keys.W) wire=!wire;
            if (e.KeyCode==Keys.R) { pitch=yaw=0; zoom=1; wire=false; }
            Invalidate();
        };
        ResizeRedraw=true;
    }

    protected override CreateParams CreateParams
    {
        get {
            var cp=base.CreateParams;
            cp.ClassStyle |= 32; // CS_OWNDC
            return cp;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        dc=GetDC(Handle);
        byte[] p=new byte[40];
        p[0]=40; p[2]=1; p[4]=37; p[9]=24; p[23]=24;
        int format=ChoosePixelFormat(dc,p);
        if (format==0 || !SetPixelFormat(dc,format,p) ||
            (rc=wglCreateContext(dc))==IntPtr.Zero || !wglMakeCurrent(dc,rc))
        {
            MessageBox.Show("Не удалось создать контекст OpenGL.");
            Close();
            return;
        }
        glEnable(0x0B71);
        glEnableClientState(0x8074);
        glEnableClientState(0x8076);
    }

    protected override unsafe void OnPaint(PaintEventArgs e)
    {
        int w=ClientSize.Width,h=ClientSize.Height;
        if (rc==IntPtr.Zero || w*h==0) return;
        double r=mesh.radius, k=r/(zoom*Math.Min(w,h));
        glViewport(0,0,w,h);
        glClearColor(0.055f,0.075f,0.12f,1);
        glClear(0x4100);
        glMatrixMode(0x1701);
        glLoadIdentity();
        glOrtho(-k*w,k*w,-k*h,k*h,-2*r,2*r);
        glMatrixMode(0x1700);
        glLoadIdentity();
        glRotatef(pitch,1,0,0);
        glRotatef(yaw,0,1,0);
        glTranslated(0,0,(mesh.min+mesh.max)/2);
        glPolygonMode(0x0408,wire ? 0x1B01 : 0x1B02);
        fixed (double* v=points, c=colors)
        fixed (int* f=indices)
        {
            glVertexPointer(3,0x140A,0,(IntPtr)v);
            glColorPointer(3,0x140A,0,(IntPtr)c);
            glDrawElements(4,indices.Length,0x1405,(IntPtr)f);
        }
        SwapBuffers(dc);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        wglMakeCurrent(IntPtr.Zero,IntPtr.Zero);
        if (rc!=IntPtr.Zero) wglDeleteContext(rc);
        ReleaseDC(Handle,dc);
        base.OnFormClosed(e);
    }
    [DllImport("user32.dll")]
    static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")]
    static extern int ReleaseDC(IntPtr h,IntPtr dc);
    [DllImport("gdi32.dll")]
    static extern int ChoosePixelFormat(IntPtr dc,byte[] p);
    [DllImport("gdi32.dll")]
    static extern bool SetPixelFormat(IntPtr dc,int n,byte[] p);
    [DllImport("gdi32.dll")]
    static extern bool SwapBuffers(IntPtr dc);
    [DllImport(GL)]
    static extern IntPtr wglCreateContext(IntPtr dc);
    [DllImport(GL)]
    static extern bool wglMakeCurrent(IntPtr dc,IntPtr rc);
    [DllImport(GL)]
    static extern bool wglDeleteContext(IntPtr rc);
    [DllImport(GL)]
    static extern void glEnable(int n);
    [DllImport(GL)]
    static extern void glEnableClientState(int n);
    [DllImport(GL)]
    static extern void glViewport(int x,int y,int w,int h);
    [DllImport(GL)]
    static extern void glClearColor(float r,float g,float b,float a);
    [DllImport(GL)]
    static extern void glClear(int n);
    [DllImport(GL)]
    static extern void glMatrixMode(int n);
    [DllImport(GL)]
    static extern void glLoadIdentity();
    [DllImport(GL)]
    static extern void glOrtho(double l,double r,double b,double t,double n,double f);
    [DllImport(GL)]
    static extern void glRotatef(float a,float x,float y,float z);
    [DllImport(GL)]
    static extern void glTranslated(double x,double y,double z);
    [DllImport(GL)]
    static extern void glPolygonMode(int face,int mode);
    [DllImport(GL)]
    static extern void glVertexPointer(int n,int type,int stride,IntPtr p);
    [DllImport(GL)]
    static extern void glColorPointer(int n,int type,int stride,IntPtr p);
    [DllImport(GL)]
    static extern void glDrawElements(int mode,int count,int type,IntPtr p);
}

