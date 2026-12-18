"""Paint the two matched lighting plates and the transparent near bank.
The mountains of cloud are layered height fields sculpted with offset brushes.
A directional horizon test casts light on recesses as well as the outer contour.
"""
import math
import numpy as np
from PIL import Image, ImageFilter
from DawnPaint import W, H, Paint, mix, ramp, rgb, bitmap, sat, smooth, save

SX, SY = 1252, 489
Y, X = np.ogrid[:H, :W]
Y, X = Y.astype('f'), X.astype('f')


def noise(w, h, cell, seed, stretch=1.):
    rng = np.random.default_rng(seed)
    buf = rng.standard_normal((max(2, int(h/cell)), max(2, int(w/(cell*stretch)))), dtype='f')
    return np.asarray(Image.fromarray(buf).resize((w, h), Image.Resampling.BICUBIC))


def fbm(w, h, cell, seed, stretch=1., gain=.52, octaves=7):
    total = np.zeros((h, w), 'f')
    for i in range(octaves):
        total += gain**i * noise(w, h, cell*2.08**-i, seed+31*i, stretch)
        if cell*2.08**-i < 1.65:
            break
    return total


def shafts(angle, seed):
    # Angular bands of incident light, not uniformly spaced graphic speed lines.
    rng = np.random.default_rng(seed)
    t = np.zeros_like(angle)
    for n, amp in [(49, .6), (178, .38), (432, .2), (1260, .11)]:
        k = np.linspace(-math.pi, math.pi, n)
        t += np.interp(angle, k, rng.normal(size=n)).astype('f')*amp
    return t


def sample_field(field, x, y):
    h, w = field.shape
    x = np.abs((x+w-1)%(2*w-2) - w + 1)
    y = np.abs((y+h-1)%(2*h-2) - h + 1)
    a, b = x.astype('i'), y.astype('i')
    c, d = (a+1)%w, (b+1)%h
    dx, dy = x-a.astype('f'), y-b.astype('f')
    return ((1-dy)*((1-dx)*field[b, a]+dx*field[b, c]) +
            dy*((1-dx)*field[d, a]+dx*field[d, c]))


def firmament():
    dist = np.hypot((X-SX)*.76, Y-SY)
    t = Y + 40*((X-SX)/W)**2 - 14*abs(X-SX)/W
    night = ramp(t, (0,'050923'), (185,'102452'), (338,'1d4680'), (452,'467ba1'),
                 (503,'9db3ce'), (530,'cfbfd4'), (611,'6e82ad'), (904,'182854'))
    day = ramp(t, (0,'102653'), (120,'1c4e88'), (224,'3985b9'), (320,'78c4dc'),
               (389,'c0deda'), (443,'ffd0a1'), (490,'ffac70'), (520,'ffc294'),
               (600,'b392ae'), (790,'546099'), (1080,'263664'))
    angle = np.arctan2(X-SX, SY-Y)
    l = shafts(angle, 431)*smooth(500, 250, Y)*smooth(-180, 220, Y)
    day = mix(day, 'fff5be', .65*np.exp(-dist**2/(375**2)) + .03*l)
    night = mix(night, '499bcf', .25*np.exp(-dist**2/(376**2)) + .018*l)
    # Translucent, broken band of stars.
    nebula = fbm(W, H, 95, 913, 1.8, .61)
    band = (Y + .43*X - 404 + nebula*15)
    haze = np.exp(-(band/115)**2) * sat(.51+.27*nebula)*smooth(423, 250, Y)
    night += haze[..., None]*np.array([29, 35, 52], dtype='f')
    pic = Paint(bitmap(night), 1)
    rng = np.random.default_rng(902)
    for i in range(2050):
        x, y = rng.uniform(0, W), rng.uniform(0, 447)
        k = haze[int(y), int(x)]
        if i > 640 and k < rng.random():
            continue
        r = .17 + 1.32*rng.random()**6
        a = min(1, rng.uniform(.15, .9)*(1-y/590) + k*.3)
        color = rng.choice(['d8fcff','b3c9ff','ffeadc','ffffff'])
        pic.dot(x, y, r, r, color, a, .5)
        if r > .95:
            pic.dot(x, y, 4*r, 4*r, '79d3ff', a*.36, 4*r)
    for x, y, s in [(565,134,11), (1592,263,8), (1132,79,7), (866,172,5), (314,194,7)]:
        pic.dot(x, y, s*1.5, s*1.5, '79ecff', .52, s*1.1)
        pic.line(np.array([[x-s*.62,y],[x,y],[x+s*.62,y]]), [0,2,0], 'c2fbff', .7)
        pic.line(np.array([[x,y-s],[x,y],[x,y+s]]), [0,2,0], 'eeeaff', .8)
    night = np.asarray(pic.finish(), 'f')[...,:3].copy()
    # Long converging cirrus: sample at an oblique angle, pre-shearing the
    # coordinates with two brush scales so the cloudlets taper into wind.
    wind = fbm(W,H,83,43,2.1)
    cirrus = fbm(W,H,44,54,6.5,.61)
    dust = sample_field(cirrus, X+122*wind, Y*.73+245+wind*10+(X-970)**2*.000195)
    wisps = smooth(.02,2.8,dust)*smooth(372,138,Y)*(.24+.76*smooth(170,925,abs(X-1000)))
    day = mix(day,'ebfeff', wisps*.53)
    night = mix(night,'607faa', wisps*.27)
    # Glassy sheets higher than the horizon clouds. Use separate perspectives
    # for wind-scoured streaks and for the underside of the scattered flecks.
    for i, (level, scale, slope) in enumerate([(336,18,-.135), (411,8,-.044), (465,4,-.011)]):
        tex = fbm(W,H,scale*1.28,303+i,7,.68)
        delta = (Y-level - np.abs(X-1080)*slope - 12*np.sin(X*.005 + 2*i))
        plane = sample_field(tex, X*.88+wind*24, delta + 577 + wind*scale*.13+3.6*dust)
        field = plane - abs(delta)/(scale*2.5) + .13*wind + .23*dust
        alpha = smooth(.15,.67,field) * smooth(-80, 255, abs(X-1020))
        edge = sat(1.2-field)*smooth(.1,.55,field)
        day = mix(day, mix(ramp(Y, (202,'6785b1'), (340,'f7af97'), (480,'ffad7d')),
                           'fff5c1', edge), alpha*.64)
        night = mix(night, mix(ramp(Y, (205,'243765'), (483,'596396')),
                               '5eaed7', edge), alpha*.53)
    # Solar disk and milk glass glare.
    day = mix(day,'ffdb96', np.exp(-(dist/222)**2)*.69)
    sun = np.hypot(X-SX,Y-SY)
    day = mix(day,'fffff9',np.maximum(smooth(34,32,sun),.59*np.exp(-(sun/62)**2)))
    night = mix(night,'9ceeff',.36*np.exp(-(sun/234)**2))
    return night, day

# z: ordinal depth of a brush dab, positive is toward the viewer. Place each
# main mass by hand. Lower, flat trailing clouds echo the horizon's perspective.
def bank(seed, forms, top, bottom, unit, flatten, base, amp, cover=1.):
    rng = np.random.default_rng(seed)
    h, w = bottom-top, W
    yy = Y[:h]+top
    relief = np.full((h,w), -4*unit, 'f')
    if base:
        wave = (np.sin(X*.0035+seed)*.5 + np.cos(X*.007+.53*seed)*.45 +
                np.sin(X*.012+2*seed)*.27 + np.cos(X*.025+seed)*.19)
        for x in np.arange(-unit, W+unit, unit*.89):
            y = base+amp*wave[0,int(np.clip(x,0,W-1))]
            r = rng.uniform(.7,1.5)*unit
            forms.append((x, y, r*1.66, r*flatten))
    # Squared ellipsoid z, with a separate penumbra channel rather than a 3D ray march.
    def dab(cx, cy, rx, ry, z, depth, n):
        left, right = max(0,int(cx-1.3*rx)), min(w,int(cx+1.3*rx)+1)
        up, down = max(0,int(cy-top-ry*1.4)), min(h,int(cy-top+1.4*ry)+1)
        if left>=right or up>=down:
            return
        dy = (yy[up:down]-cy)/ry
        dx = (X[:,left:right]-cx)/rx
        rr = dx*dx + dy*dy
        shape = z + depth*(np.sqrt(np.maximum(0,1-rr)) - 9*np.maximum(0,rr-1))
        view = relief[up:down,left:right]
        np.maximum(view, shape, out=view)
        if n and rx>3 and ry>1.4:
            for j in range(9 if n>1 else 6):
                ang = (j+rng.random()) * math.tau/(9 if n>1 else 6)
                mag = rng.uniform(.52,.94)
                r = rng.uniform(.16,.46)
                dab(cx+rx*math.cos(ang)*mag, cy+ry*math.sin(ang)*mag,
                    rx*r, ry*r*rng.uniform(.78,1.32), z+depth*rng.uniform(.17,.74),
                    depth*r, n-1)
    for i,(cx,cy,rx,ry) in enumerate(forms):
        depth = max(.43*unit, .5*ry/flatten+.3*rx)
        dab(cx, cy, rx, ry, .14*(cy-(base or (top+bottom)*.5))+rng.uniform(-.14,.14)*unit,
            depth, 3 if ry>44 else (2 if ry>7 else 1))
    # Turbulent, subtly anisotropic, painterly contours. No straight cut at the sky.
    c = max(6, unit*flatten*.43)
    edge = fbm(w,h,c,seed*7, .77+.7/flatten,.56)
    dx = fbm(w,h,c*.87,seed+80, 1.12, .56)
    x = np.clip(X + dx*.19*c,0,w-1.01)
    y = np.clip(Y[:h]+.18*c*edge,0,h-1.01)
    z = sample_field(relief, x,y)
    fine = fbm(w,h,max(5,c*.44),seed+376, 1.75, .55)
    z += (.052*edge + .018*fine + .008*dx)*unit
    mask = smooth(-.23*unit,-.11*unit,z)*smooth(top+1, top+6, yy)
    if bottom < H:
        mask *= smooth(bottom-1,bottom-.19*h,yy)
    # Estimate forward scattering toward the sun with occlusion at four scales.
    side = np.clip((SX-X)/460, -1, 1)
    vy = (.45 + .52*(1-np.abs(side)) + .22*sat((yy-530)/410))*flatten
    dz = np.minimum(z, 1.86*unit)
    g_y, g_x = np.gradient(np.asarray(bitmap(np.clip((dz/unit+1)*78,0,255)).filter(ImageFilter.GaussianBlur(max(.4,unit*.013))),'f')*unit/78)
    normal = (g_y*vy - g_x*side)/np.sqrt(.55+g_x*g_x+(g_y*flatten)**2)
    light, edge_light = 0.,0.
    for i, (r, weight) in enumerate([(1.6,.21),(.66,.36),(.27,.27),(.092,.16)]):
        length = r*unit
        other = sample_field(dz,np.clip(X+side*length,0,w-1.01),
                             np.clip(Y[:h]-vy*length,0,h-1.01))
        horizon = (dz-other)/length
        light = light + weight*sat(.28+.48*horizon)
        edge_light = edge_light + weight*sat(.59*horizon)
    delta = sat(.54*light+.26*edge_light+.21*sat(.14+normal*.96)+.039*edge+.016*fine)
    val = delta
    # A few broad cel shapes inside soft brushwork.
    val = .48*val + .18*smooth(.17,.24,val)+.14*smooth(.33,.4,val)+.2*smooth(.54,.62,val)
    val = sat(val + .036*edge + .026*fine)
    rim = smooth(.65, .935, .45*edge_light+.39*val+.16*sat(normal+.3))
    if base:
        # Fill the underside so no sky leaks through a sea of distant cloud.
        floor = smooth(base+amp*.43,base+amp*.62+unit*flatten*.29, yy+edge*.11*unit*flatten)
        val = val*mask + (1-mask)*(.19+.075*edge+.04*fine)
        mask = np.maximum(mask,floor)
    return (slice(top,bottom), slice(None)), mask*cover, val, rim


def tint(part, v, rim, near):
    y = Y[part]
    f = np.hypot((X-SX)*.61,(y-SY)*1.34)
    heat = np.exp(-(f/(434-57*near))**2)
    dist = (.70*(1-near)+.23*smooth(1060,425,y))*(1-.5*near)
    day = ramp(v, (.02,'152149'), (.18,'243569'), (.39,'485e9a'), (.6,'888ec2'),
               (.73,'e8acb0'), (.85,'ffcb9c'), (.94,'ffe3a4'), (1,'fffadb'))
    night = ramp(v, (0,'050c25'), (.2,'0d1b43'), (.45,'1e3064'), (.65,'30518c'),
                 (.8,'4088c0'), (.95,'81caf0'), (1,'a4ebff'))
    # The haze has an optical depth: keep fine bright edges, lift dark crevices.
    day = mix(day, 'dba2b2', dist*(.79-.53*v))
    day = mix(day, 'ffb278', sat(heat*.61+dist*heat*.26)*(1-.62*v))
    day = mix(day, 'ffefbd', sat(heat**2*(.23+.5*v)+rim*.73))
    night = mix(night,'526a9e',dist*(.9-.66*v))
    night = mix(night,'77bdde',heat*sat(.54*dist+.38*v))
    night = mix(night,'86d9ff',rim*.46)
    return night,day


def main():
    night, morning = firmament()
    layers = [
        (81, [], 435,H, 14,.47, 514,9, .02),
        (98, [(195,502,220,36),(367,486,85,47),(1604,508,103,35),(1790,479,155,73)],
         328,H, 33,.48,541,12, .16),
        (97, [(29,475,146,98),(150,513,137,90),(224,488,75,43),(336,550,157,53),
              (554,582,119,42),(1381,564,125,22),(1744,542,184,85),(1900,410,153,141)],
         171,H, 57,.56,603,32, .34),
        (36, [(32,330,177,153),(137,425,130,122),(241,496,101,94), (310,590,163,64),
              (418,562,100,54),(537,635,147,74),(646,686,168,53),(840,712,137,31),
              (1460,640,116,45),(1629,583,159,76),(1786,572,170,111),(1920,563,130,110)],
         64,H, 93,.61,716,51, .55),
        (192, [(28,575,198,130),(192,641,104,85),(355,717,177,111),
               (621,793,225,81),(809,835,135,43),(1078,864,192,64),(1232,756,102,44),
               (1421,752,248,87),(1638,683,134,84),(1876,591,197,179),(1846,770,179,135)],
         224,H, 116,.62,936,42, .78),
        (45, [(0,766,193,144),(225,820,163,123),(448,930,213,95),(752,1052,232,115),
              (1151,1009,255,96),(1432,926,189,117),(1619,865,143,91),
              (1809,861,203,189),(1950,684,101,120)],401,H,160,.74,1142,50,.94),
    ]
    for i, spec in enumerate(layers):
        print('cloud bank',i,flush=True)
        p, a, v, rim = bank(*spec[:-1])
        cool, warm = tint(p,v,rim,spec[-1])
        night[p] = mix(night[p], cool, a)
        morning[p] = mix(morning[p], warm, a)
        if i in (0,1,2,3,4):
            fog = np.exp(-((Y-526-i*47)/(22+9*i))**2)*sat(.43+.22*fbm(W,H,15+i*14,i+42,10))
            morning = mix(morning,'ffdab0', fog*(.58 if i<3 else .35))
            night = mix(night,'7bb4db', fog*(.51 if i<3 else .30))
    streaks = shafts(np.arctan2(X-SX,Y-SY),299)
    dist = np.hypot((X-SX)*.79,Y-SY)
    haze = np.exp(-(dist/379)**2)*(.08+.055*streaks)*smooth(467,620,Y)
    halo = np.exp(-(dist/143)**2)
    morning = mix(morning,'ffdeb1',sat(haze*1.67))
    morning += (halo+.26*np.exp(-(dist/323)**2))[...,None]*np.array([52,27,12],'f')
    morning += (np.exp(-np.abs(Y-SY)/6 - np.abs(X-SX)/216))[...,None]*np.array([31,17,9],'f')
    night = mix(night,'90d7ff',sat(haze))
    # Dust in the sunbeams creates a soft diagonal plane over the sharp banks.
    for k, a, intensity in [(1.79, .09, .24), (.84, .045, .18), (.23,.025,.15), (-1.43,.07,.11)]:
        u = (X-SX)+k*(Y-SY)
        size = 25 + np.abs(Y-SY)*a
        ray = smooth(490,640,Y)*np.exp(-(u/size)**2)*intensity*smooth(1110,567,Y)
        morning = mix(morning, 'fff1c5',ray)
        night = mix(night,'87ccf7', ray*.49)
    save('Night',bitmap(night))
    save('Morning',bitmap(morning))
    # Near bank is a straight-alpha cel, with a genuinely open centre.
    p,a,v,rim = bank(265, [(-19,909,244,166),(126,985,258,177),(369,1036,197,94),
                         (468,1113,225,87),(1781,1041,219,132),(1612,1099,214,96),
                         (1913,954,166,162)], 533,H,176,.78,None,0)
    _, warm = tint(p,v,rim,1.)
    front = np.zeros((H,W,4),'f')
    front[p] = np.dstack((warm, a*255))
    save('Clouds',bitmap(front))


if __name__ == '__main__':
    main()
