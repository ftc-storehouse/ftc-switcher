using System.Drawing.Imaging;
using System.Numerics;
using static FtcSwitcher.True3D.D3D11Native;

namespace FtcSwitcher.True3D;

internal sealed unsafe class PerformanceComposite : IDisposable
{
    private IntPtr _shader, _buffer;
    private readonly IntPtr[] _textures = new IntPtr[6];
    private struct Ink
    {
        public Vector4 Clock, Direction, State, Paper, Hue, Edge, Hand, Head;
    }
    private Ink _ink;
    public void Configure(PerformanceTimeline timeline, PerformanceFrame f, bool clear, bool silhouette, bool reduce)
    {
        _ink.Clock = new(f.Time, f.HitDelta, f.Charge, f.Impact * (reduce ? .18f : 1));
        _ink.Direction = new(timeline.IsFilm ? 1 : 0, timeline.IsDawn ? 1 : 0, f.EyeMix, (int)timeline.Skill.Archetype);
        _ink.State = new(f.Variant, f.Step, f.Trail, f.Weight);
        _ink.Paper = new(0, clear ? 1 : 0, silhouette ? 1 : 0, reduce ? .4f : 1);
        _ink.Hue = new(Vector3.SquareRoot(timeline.Primary), f.Dress);
        _ink.Edge = new(Vector3.SquareRoot(timeline.Accent), f.Duration);
    }
    public PerformanceComposite(IntPtr device)
    {
        try
        {
            _shader = CreatePixelShaderFromBytes(device, GetOrCompileShaderBytecode(Shader, "Perform", "ps_5_0"));
            _buffer = CreateBuffer(device, new D3D11_BUFFER_DESC { ByteWidth = (uint)sizeof(Ink), BindFlags = D3D11_BIND_CONSTANT_BUFFER });
            string[] names = ["Night", "Morning", "Clouds", "Face", "Iris", "Lid"];
            for (int i = 0; i < names.Length; i++)
            {
                using var stream = typeof(PerformanceComposite).Assembly.GetManifestResourceStream($"FtcSwitcher.DawnArt.Dawn{names[i]}.png")!;
                using var bitmap = new Bitmap(stream);
                var data = bitmap.LockBits(new(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                IntPtr texture = 0;
                try
                {
                    texture = CreateTexture2D(device, new D3D11_TEXTURE2D_DESC
                    {
                        Width = (uint)data.Width,
                        Height = (uint)data.Height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                        SampleDescCount = 1,
                        Usage = D3D11_USAGE_IMMUTABLE,
                        BindFlags = D3D11_BIND_SHADER_RESOURCE
                    }, data.Scan0, (uint)data.Stride);
                    _textures[i] = CreateShaderResourceView(device, texture);
                }
                finally { bitmap.UnlockBits(data); SafeRelease(ref texture); }
            }
        }
        catch { Dispose(); throw; }
    }
    public void Bind(D3D11SceneRenderer scene, Matrix4x4 vp)
    {
        var a = scene.Animator;
        Vector2 Project(Vector3 p)
        {
            var h = Vector4.Transform(new Vector4(p, 1), vp);
            return new Vector2(.5f) + new Vector2(h.X, -h.Y) * (.5f / Math.Max(.1f, h.W));
        }
        var tip = Project(a.RightWeaponTipWorld);
        _ink.Paper.X = (float)scene.Width / scene.Height;
        _ink.Hand = new(Project(a.RightHandWorld.Translation), tip.X, tip.Y);
        var foot = Project(a.FootContactWorld);
        _ink.Head = new(Project(a.HeadWorld + new Vector3(0, .12f, 0)), foot.X, foot.Y);
        var ctx = scene.ContextPtr;
        var data = _ink;
        UpdateSubresource(ctx, _buffer, (IntPtr)(&data));
        PSSetConstantBuffers(ctx, 5, _buffer);
        fixed (IntPtr* ptr = _textures) PSSetShaderResources(ctx, 2, 6, ptr);
        PSSetShader(ctx, _shader);
    }
    public void Dispose()
    {
        foreach (ref var p in _textures.AsSpan()) SafeRelease(ref p);
        SafeRelease(ref _buffer); SafeRelease(ref _shader);
    }
    private const string Shader = """
    Texture2D sceneTex : register(t0);
    Texture2D glowTex : register(t1);
    Texture2D night : register(t2);
    Texture2D morning : register(t3);
    Texture2D clouds : register(t4);
    Texture2D face : register(t5);
    Texture2D iris : register(t6);
    Texture2D lid : register(t7);
    SamplerState ink : register(s0);
    cbuffer Ink : register(b5) {
        float4 beat, shot, state, paper, hue, edge, hand, head;
    };
    float2 rot(float2 p,float a) {
        float c=cos(a),s=sin(a);
        return float2(c*p.x-s*p.y,s*p.x+c*p.y);
    }
    float3 portrait(float2 uv,float t) {
        uv=(uv-.5)*(.991-.21*smoothstep(.08,.94,t))+.5;
        float2 p=uv*float2(1920,1080);
        float u=(p.x-366)/1204, d=u-.5, h=4*u*(1-u), y=p.y-550-157*u;
        float v=max(-y-h*(359-127*d+334*d*d),y-h*(226-95*d+325*d*d));
        float3 flesh=face.SampleLevel(ink,uv,0).rgb;
        float2 shift=float2(.035,-.045)*(1-smoothstep(.0,.45,t));
        float3 c=lerp(flesh,iris.SampleLevel(ink,uv+shift,0).rgb,1-smoothstep(-2,1,v));
        float4 lashes=lid.SampleLevel(ink,uv,0);
        float glow=exp(-abs(uv.y-.582+.05*(uv.x-.55))*145)*exp(-abs(uv.x-.55)*6);
        c+=glow*float3(1,.83,.45)*sin(saturate((t-.26)*1.55)*3.14159)*paper.w;
        return lerp(c,lashes.rgb,lashes.a);
    }
    float3 sky(float2 uv,float t,float dawn,float split) {
        float2 q=(uv-.5)*.927+.5+float2(.015*sin(t),-.01*cos(t));
        q.y-=sign(split)*.022*smoothstep(2.95,3.23,t)*(1-smoothstep(3.25,3.66,t));
        float3 c=lerp(night.SampleLevel(ink,q,0).rgb,morning.SampleLevel(ink,q,0).rgb,dawn);
        float4 bank=clouds.SampleLevel(ink,(uv-.5)*(.89+.07*dawn)+.5+float2(.04*sin(.85*t),-.018),0);
        c=lerp(c,bank.rgb*lerp(float3(.31,.54,.8),1,dawn),bank.a);
        return c;
    }
    float rand2(float2 p) {
        float3 k=frac(p.xyx*float3(.1031,.1099,.13787));
        k+=dot(k,k.yzx+33.33);
        return frac((k.x+k.y)*k.z);
    }
    float spark(float2 p,float t) {
        float2 g=p*8+float2(-.7,1.38)*t;
        float s=rand2(floor(g));
        float2 d=frac(g)-.23-s*.52;
        d=rot(d,s*3+t);
        return smoothstep(.48,.74,s)*(.6+.4*sin(t*4+s*94))*
            (1-smoothstep(.005,.035,abs(d.x)*2+abs(d.y)*.54));
    }
    float4 quill(float2 p,float t) {
        float2 q=rot(p,-.74+sin(t*6)*.42)*6;
        float x=q.x,y=q.y-.57*x*x+.12;
        float w=saturate(1-4*x*x)*(.134-.09*x);
        w*=.62+.38*smoothstep(.0,.21,frac(x*10-abs(y)*9));
        float spine=1-smoothstep(.002,.009,abs(y));
        float a=(1-smoothstep(w,w+.009,abs(y)))*(1-smoothstep(.487,.51,abs(x)));
        return float4(lerp(lerp(float3(.43,.75,.91),1,smoothstep(-.095,.022,y)),float3(1,.74,.36),spine),a);
    }
    float4 Perform(float4 pos:SV_POSITION,float2 uv:TEXCOORD0):SV_TARGET {
        float t=beat.x,dt=beat.y,charge=beat.z,impact=beat.w;
        float aspect=paper.x;
        float2 ratio=float2(aspect,1);
        float2 p=(uv-.5)*ratio;
        float2 art=(uv-.5)*min(float2(aspect/1.77778,1.77778/aspect),1)+.5;
        float4 s=sceneTex.SampleLevel(ink,uv,0);
        float a=saturate(s.a);
        if(paper.z>.5) return float4((1-a).xxx,1);
        if(shot.z>.999) return float4(portrait(art,(t-.52)/.63),1);
        float3 x=max(0,s.rgb/max(.001,a)+glowTex.SampleLevel(ink,uv,0).rgb*.10);
        float3 actor=pow(saturate((x*(x*2.51+.03))/(x*(x*2.43+.59)+.14)),.454545);
        bool hero=shot.x*shot.y>.5;
        float m=hero?.54:((state.y==1)?-.69:.35+.09*fmod(state.x,4));
        float split=p.y-m*p.x;
        if (shot.y>.5 && !hero) {
            float2 anchor=(clamp(hand.xy,.28,.72)-.5)*ratio;
            float dx=p.x-anchor.x;
            float up=state.y==1?-1:1;
            split=p.y-anchor.y-up*(.24*dx-.63*dx*dx+.36*dt);
            if(state.y>1.5) split=dx+.42*(p.y-anchor.y)+.14*(p.y-anchor.y)*(p.y-anchor.y);

        }
        float dawn=hero?smoothstep(.025,.49,dt-abs(split)*.49):0;
        float3 bg=0;
        if(paper.y<.5) {
            bg=sky(art,t,dawn,split);
            if(!hero) {
                float shade=dot(bg,float3(.299,.587,.114));
                float3 tint=lerp(hue.rgb,edge.rgb,smoothstep(.16,.94,uv.y));
                float strength=.18+.52*charge;
                bg=lerp(bg*float3(.55,.61,.78),tint*shade,strength)+.038*hue.rgb;
                if(shot.x>.5) {
                    float band=abs(p.y+sin(p.x*4+t*.65+state.x)*.12+.21);
                    float wisp=saturate(.7+.32*sin(art.x*27-t+state.x));
                    bg+=.19*charge*edge.rgb*exp(-band*9)*wisp;
                }
            }
            bg*=1-.52*dot(p,p);
        }
        float2 emitter=(uv-hand.xy)*ratio;
        float2 tip=(uv-hand.zw)*ratio;
        float r=length(emitter),l=length(p);
        float protect=smoothstep(.071,.175,length((uv-head.xy)*ratio));
        float fade=smoothstep(-.155,-.012,dt)*(1-smoothstep(.044,.51,dt));
        float3 primary=hue.rgb, gold=edge.rgb;
        float heat=0, rim=0;
        int kind=shot.w;
        float theta=atan2(emitter.y,emitter.x+.00001);
        float front=max(0,dt)*1.67;
        float wind=sin(theta*12+state.x);
        if(kind==0 || kind==6) {
            float v=abs(sin(theta*(kind==0?7:6)+floor(r*8)*.17+state.x));
            rim=(1-smoothstep(.001,.01,r*v))*step(.02,r)*step(r,.18+front);
            heat=exp(-abs(r-front)*32)+step(v,.2)*exp(-r*6);
            if(kind==6) heat+=.6*step(abs(cos(theta*6)),.42)*step(r,.25+front)*exp(-r*5);
        }
        else if(kind==2 || kind==5 || kind==10) {
            float ring=abs(r-.19-.08*charge-front*.43);
            heat=exp(-ring*44)*(.68+.32*sin(36*theta+17*t))+exp(-r*12);
            rim=step(ring,.004)+step(abs(ring-.026),.002)*step(.1,wind);
            bg=lerp(bg,float3(.018,.026,.08),charge*(1-smoothstep(.05,.29,r)));
        }
        else if(kind==4) {
            float beam=abs(emitter.y+emitter.x*.165);
            float mask=smoothstep(-.02,.02,emitter.x*sign(.5-hand.x));
            heat=exp(-beam*20)*mask;
            rim=(1-smoothstep(.002,.035,beam))*mask;
        }
        else if(kind==7) {
            float fire=abs(emitter.x+.047*sin(emitter.y*24+t*16)+.025*sin(emitter.y*49+t*23));
            heat=exp(-fire*9)*saturate(1+emitter.y*1.9)*step(emitter.y,.08);
            rim=step(.61,heat);
        }
        else if(kind==8 || kind==9) {
            float2 g=rot(emitter,kind==8?.7:0)*float2(15,26);
            float dice=rand2(floor(g)+floor(t*15));
            heat=step(.68,dice)*exp(-r*3);
            rim=heat*step(.35,abs(frac(g.x)-.5));
        }
        else {
            float cut=abs(split);
            if(kind==3) cut=min(cut,min(abs(p.y+.52*p.x+.118),abs(p.y+.077*p.x-.11)));
            heat=exp(-cut*53)*(.70+.30*sin(p.x*21));
            rim=1-smoothstep(.001,.007,cut);
        }
        // Layered magic beyond the silhouette. A distinct anticipation and release per family.
        if (shot.y<.5) {
            float surge=smoothstep(-.85,-.015,dt)*(1-smoothstep(.11,.94,dt));
            float2 axis=rot(emitter,.18*state.x);
            float alpha=atan2(axis.y,axis.x+.00001);
            float swirl=alpha*3.0+12*r-4*t;
            float space=step(.0,paper.y-.5);
            float energy=0;
            if(kind==5 || kind==2 || kind==10) {
                float angle=alpha+t*.66;
                float radius=.36+.18*charge+.33*front;
                float sector=fmod(angle+15.708,.785398)-.392699;
                float d=abs(r*cos(sector)-radius*.805);
                float dent=abs(r-radius);
                float lines=exp(-dent*360)+.66*exp(-abs(dent-.021)*390);
                float rune=step(.48,sin(80*angle))*step(.018,dent)*step(dent,.038);
                if(kind==5) energy=lines+.84*exp(-d*410)+rune*.58;
                else {
                    float spiral=abs(sin(swirl+cos(5*alpha+.73*t)*.31));
                    energy=lines*.42+exp(-spiral*11)*exp(-dent*7)*1.38;
                }
            }
            else if(kind==0 || kind==6) {
                // Radial facets separate into smaller flying shards.
                float ray=frac(alpha*4.77465+.5);
                float seed=rand2(floor(alpha*4.77465+.5).xx);
                float dist=abs(ray-.5)*r;
                float edgeDist=abs(r-.18-.43*seed-.26*front);
                float crystal=dist+edgeDist*(.31+seed*.28);
                energy=(1-smoothstep(.021,.025,crystal))*step(.16,seed);
                energy+=exp(-abs(crystal-.039)*510);
                if(kind==6) energy+=.46*exp(-abs(sin(6*alpha))*30)*saturate(1-r);
            }
            else if(kind==4) {
                float2 pulse=emitter*float2(3.6,1);
                energy=exp(-abs(length(pulse)-.15-front)*86);
                energy+=exp(-abs(abs(emitter.y+emitter.x*.165)-.058)*288)*smoothstep(-.02,.13,emitter.x*sign(.5-hand.x));
            }
            else if(kind==7) {
                float flame=sin(axis.x*30+cos(6*axis.y+7*t))+sin(axis.x*50+axis.y*13+4*t);
                energy=exp(-abs(emitter.y+.09*flame+.28+.14*front)*27)*saturate(1-abs(emitter.x));
            }
            else if(kind==8 || kind==9) {
                float2 grid=rot(p,kind==8?.7:.0)*float2(8,5)+float2(.4*t,1.2*t);
                float2 cell=abs(frac(grid)-.5);
                float box=max(cell.x,cell.y);
                energy=exp(-abs(box-.29)*70)*step(.71,rand2(floor(grid)));
            }
            else {
                float offset=abs(split-.063*sin(4*p.x+t)-.13*front);
                energy=.87*exp(-offset*145)+.48*exp(-abs(offset-.044)*200);
                if(kind==3) energy+=exp(-abs(p.y-p.x*.79+.21)*300);
            }
            float3 layer=lerp(primary,gold,.5+.5*cos(swirl))*energy*surge*paper.w;
            bg+=layer*.76*(1-space);
            heat+=.54*energy;
        }
        float3 dust=lerp(primary,gold,.57)*spark(p,t);
        float3 light=primary*(.42*heat+.20*rim)+float3(1,.96,.85)*rim*.77;
        float3 bloom=light*fade+primary*.41*exp(-18*r)*charge+gold*.56*state.z*exp(-26*length(tip));
        float flash=hero?impact:.12*impact;
        if (shot.y>.5) {
            // Tapered wake, parallel ink marks and wind crossing the edge.
            float stroke=abs(split+.023*cos(p.x*4)-.042);
            if(state.y>1.5) {
                float2 ground=(uv-head.zw)*ratio;
                float shock=length(ground*float2(1,4.3));
                bloom+=gold*exp(-abs(shock-.12-max(dt,0)*1.6)*70)*fade;
            }
            float width=.023*max(0,1-abs(p.x)*1.33);
            float slash=(1-smoothstep(width,width+.004,stroke))*smoothstep(-.144,.012,dt)*(1-smoothstep(.023,.245,dt));
            float scars=exp(-abs(stroke-.068)*400)*smoothstep(.01,.75,sin(p.x*15+3*t));
            float cuts=exp(-abs(stroke-.086)*600)*smoothstep(.12,.6,cos(p.x*19));
            bloom+=primary*(slash*.62+fade*(scars+cuts)*.89);
            float2 vortex=p-float2(-.06,.02);
            float polar=atan2(vortex.y,vortex.x+.0001);
            float band=polar*65+state.y*19;
            float dash=rand2(floor(band).xx);
            float burst=step(.81,dash)*smoothstep(.24,.47,l+.13*sin(dash*23)-dt*.4)
                *(1-smoothstep(.01,.095+.13*impact,abs(frac(band)-.5)));
            bloom+=gold*burst*fade*(.29+impact*.61);
            if(hero) {
                float orbit=smoothstep(1.22,1.8,t)*(1-smoothstep(2.14,2.46,t));
                float2 arc=rot(p,.26);
                float ellipse=length(arc*float2(1,3.6));
                float curve=abs(ellipse-.53-.12*sin(2.5*t)-.06*cos(arc.x*9+3*t));
                float orbitLine=exp(-curve*100)+.32*exp(-curve*15);
                float arcMask=smoothstep(-.52,.70,sin(t*7+arc.x*4+arc.y*12));
                bloom+=orbit*orbitLine*arcMask*lerp(gold,primary,step(arc.y,0))*(1-a*step(arc.y,0));
            }
        }
        bg=lerp(bg,float3(.027,.043,.108),flash);
        actor=lerp(actor,float3(.92,.97,1),flash*.89);
        float3 col=lerp(bg,actor,a);
        if(hero) {
            float gap=smoothstep(.01,.46,dt)*(1-smoothstep(.42,1.14,dt));
            bloom+=gold*exp(-abs(split)*12)*gap*.74;
            if(t<.57 || t>4.18) {
                float u=smoothstep(4.2,4.82,t);
                float2 loc=t<.57?float2(.17+.15*t,.08+.73*t):lerp(float2(.16,.12),clamp(hand.xy,.14,.87),u);
                float4 leaf=quill((uv-loc)*ratio,t);
                col=lerp(col,leaf.rgb,leaf.a*(1-smoothstep(4.85,5.18,t)));
            }
        }
        if (hero && dt>.05 && dt<1.34) {
            float2 cells=(p+float2(-.24,.28)*dt)*float2(4,3);
            float seed=rand2(floor(cells));
            float2 q=(frac(cells)-.5+float2(.36*(seed-.5),.47*(frac(seed*137)-.5)))*float2(.25,.3333);
            float4 plume=quill(rot(q,t*1.8+seed*28)*(1.62+seed*1.58),t+seed);
            float blend=smoothstep(.05,.33,dt)*(1-smoothstep(.99,1.28,dt));
            col=lerp(col,plume.rgb,plume.a*blend*step(.42,seed)*protect);
        }
        float2 dist=min(uv,1-uv);
        float border=paper.y>.5?smoothstep(.002,.12,min(dist.x,dist.y)):1;
        float3 fx=(bloom*paper.w+dust*(.38+.5*charge))*border*lerp(1,protect,a)*state.w;
        col=saturate(col+fx);
        if(shot.z>0) col=lerp(col,portrait(art,(t-.52)/.63),shot.z);
        return float4(col,paper.y>.5?max(a,max(col.r,max(col.g,col.b))):1);
    }
    """;
}
