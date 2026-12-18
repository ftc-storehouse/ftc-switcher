"""Shino, the instant before the draw. All paths are original; coordinates
refer to a 1920 by 1080 animation layout. Geometry matches PerformanceComposite.cs.
"""
import math
import numpy as np
from PIL import Image
from DawnPaint import W, H, OUT, Paint, rgb, ramp, bitmap, mix, save, sat, smooth, bezier

Y, X = np.ogrid[:H, :W]
Y, X = Y.astype('f'), X.astype('f')


def lids(x):
    t = (x-366)/1204
    d = t-.5
    h = 4*t*(1-t)
    slope = 550 + 157*t
    return slope-h*(359-127*d+334*d*d), slope+h*(226-95*d+325*d*d)


def at_lid(start, end, upper, offset=0.):
    x = np.linspace(start, end, 220)
    return np.stack((x, lids(x)[0 if upper else 1] + offset), axis=1)


def glow(pic, x,y, rx,ry, col, strength):
    return mix(pic,col,np.exp(-(((X-x)/rx)**2+((Y-y)/ry)**2))*strength)


def skin():
    light = (.51*X+Y)/1900
    base = ramp(light,(0,'73527d'), (.16,'b57489'), (.34,'eaa090'),
                (.46,'ffc6ae'), (.67,'ffe2c4'), (.92,'fff9e0'))
    base = glow(base,1110,327,638,426,'d3706e',.35)
    base = glow(base,534,931,465,199,'fa685e',.42)
    base = glow(base,1644,661,310,215,'fba78b',.48)
    base = glow(base,1550,892,740,211,'fffce1',.65)
    base = glow(base,68,656,372,599,'776499',.57)
    p = Paint(bitmap(base))
    # Three planes of light: bangs, socket, long light on the cheek.
    p.fill('0 0 L1920 0 L1920 274 Q1693 275 1628 362 L1609 309 L1459 307 L1406 246 L1402 279 '
           'Q1190 176 1091 188 L989 116 L987 173 L886 147 Q754 98 556 206 L521 150 '
           'Q348 248 298 508 L263 866 L0 958', '694377', .26, 6)
    p.fill('0 339 C329 96 709 124 953 197 C1123 239 1308 349 1541 688 '
           'C1280 547 717 462 448 717 Q205 750 0 889', 'ad536b',.22,43)
    p.fill('0 361 Q181 342 372 268 C302 424 338 748 555 960 '
           'Q462 927 426 897 L483 961 Q333 850 286 744 Q285 882 415 1090 L0 1090','673a62',.22,1.8)
    p.fill('1317 1092 C1439 1032 1658 978 1927 909 L1927 1092','fffcdb',.83,2)
    p.fill('1815 0 C1788 193 1808 490 1934 672 L1930 -10','ce7272',.28,9)
    p.fill('1902 216 C1911 617 1783 779 1492 875 Q1840 828 1930 544 L1930 403','fffddb',.53,12)
    p.line('1549 1008 C1706 964 1792 949 1920 886', [0,6,1], 'ffffff',.55,3)
    # Brow, sparse individual hairs at the bridge and a long tapered tail.
    brow = '290 214 C570 -48 943 11 1286 165 C1373 205 1435 234 1474 238 '
    p.line('373 174 C713 -77 1175 168 1509 244',[0,61,53,14], '643651',.28,21)
    p.fill(brow+'Q1455 252 1437 249 L1460 262 L1427 258 L1437 279 '
           'C1129 146 706 -51 290 214','302037')
    p.line('365 163 C666 -25 1053 79 1390 244',[0,8,14,5,1],'594056',.8)
    p.line('392 146 C636 0 863 57 977 76',[1,3,0],'9a666e',.73)
    for i in range(5):
        p.line(bezier((1339,212+7*i),(1411,235+7*i),(1451,251+6*i),(1489-6*i,248+8*i)),
               [1,3+i*.5,0], '45283f', .86)
    p.line('317 207 C482 89 638 44 761 57', [0,3,0], '482437')
    p.line('243 237 Q397 128 471 116',[0,2,0],'663946')
    # Warm broken strokes following the orbital fold.
    p.line('425 355 C666 -37 1221 126 1481 530',[0,6,2,0], 'a04a5c',.78,1.1)
    p.line('505 256 C694 74 899 156 1103 204',[0,2,0],'8f4656',.64)
    p.line('1264 310 Q1379 389 1441 484',[0,3,0],'923f47',.75)
    p.line('477 289 Q543 204 655 174',[0,10,0],'ffe8cc',.74,2.6)
    # Lower waterline, not a black contour all around the eye.
    p.line(at_lid(366,1570,False,13), [3,49,53,19,3,4,9,24,34,3], 'c35764', .37,17)
    p.line(at_lid(366,1570,False,6), [30,35,16,4,4,6,4,8,13,19,1],'d57b78',.87,1)
    p.line(at_lid(366,1530,False,1), [39,24,9,6,1,2,3,2,7,8,0], '8b3e51')
    p.line(at_lid(363,760,False,3), [31,28,14,8,3,0], '3c2138')
    p.line(at_lid(392,618,False,10), [3,7,4,0], '84424d')
    p.line(at_lid(622,1050,False,0), [0,7,6,3,0], 'fff9df',.9)
    p.line(at_lid(986,1415,False,3), [0,4,2,0], 'fffff6')
    p.line(at_lid(1318,1567,False,1), [0,3,5,12,10], '833941')
    p.line(at_lid(1390,1520,False,4), [0,4,2,0], 'f89c79')
    p.fill('1512 751 Q1545 724 1565 696 L1580 707 Q1561 725 1512 751', 'ac4548')
    p.line('1567 711 Q1579 715 1598 713',[5,4,0],'b65953')
    p.line('1159 875 Q1276 873 1317 851',[0,2.5,0], 'ac5354',.68)
    p.line('671 823 Q811 879 910 876',[0,4,0],'ba5559', .66)
    for x,span,drop,w in [(414,89,11,13),(438,83,24,12),(459,60,24,7),(491,93,44,12),
                          (504,77,53,8),(534,66,45,8),(557,36,25,5),(596,65,57,8),
                          (611,41,50,5),(673,38,43,6),(711,27,28,4),(795,19,33,3.4)]:
        y = lids(x)[1]+3
        p.line(bezier((x+10,y+4),(x-17,y+7),(x-span*.64,y+drop*.9+8),(x-span,y+drop)),
               [w*1.1,w,.62*w,0], '51263a' if x<650 else 'a34e53')
    p.line('455 702 Q516 748 527 765',[0,3,0],'ffd59d')
    # Cheek hatching in small irregular groups and two lashes of reflected light.
    rng = np.random.default_rng(363)
    for x in [405,432,449,465,491,502,525,581,602,617,637,663,692,703,731,781,804,1389,1403,1430]:
        y = 864+(x-445)*.24+rng.uniform(-22,24) if x < 1000 else rng.uniform(854,870)
        l = rng.uniform(24,78) if x<1000 else rng.uniform(14,35)
        p.line(bezier((x,y),(x-l*.15,y+l*.2),(x-l*.41,y+l*.69),(x-l*.64,y+l)),
               [0,rng.uniform(2,5),0], 'cb4f4a',.68 if x<950 else .45,.55)
    p.dot(660,894,49,22,'ffb96d',.84,25)
    p.fill('613 883 Q663 873 712 909 L687 904 Q664 904 637 896', 'fff8dc',.96,.7)
    p.dot(597,883,8,5,'fffdf0')
    p.dot(745,919,5,3,'fff3d1')
    return p.finish()


def lashes():
    p = Paint()
    lash = '28152b'
    # Deeply curved, everted brush tip. The main edge follows the same quartic
    # as the aperture so the painted connection survives in-between poses.
    base = at_lid(366,1571,True)
    p.line(base, [38,84,129,119,110,90,82,54,26,12,3], 'be505a',.63,21)
    p.line(at_lid(390,1509,True,-42),[0,123,112,94,86,48,30,5,0], '83384c',.29,5)
    p.line(at_lid(420,1460,True,-32),[0,83,87,81,60,28,3,0], '9a4351',.63)
    p.line('448 324 C757 14 1245 261 1503 579',[0,7,0],'592336',.94)
    p.line('567 236 Q697 156 808 171',[0,4,0],'592336',.9)
    p.line('1018 211 C1175 247 1421 431 1511 602',[0,4,3,0],'8b4143',.9)
    p.line('609 205 Q770 123 964 188',[0,7,0], 'ffd3a4',.94)
    # Fill between the tip, the orbital crest and the calculated ink edge.
    outside = '366 552 Q316 540 223 423 Q295 465 370 425 C558 117 934 114 1234 341 Q1392 448 1570 707'
    from DawnPaint import path
    p.stamp(np.vstack([path(outside),base[::-1]]),lash)
    p.line(base,[42,40,30,22,19,20,17,14,10,7,2], lash)
    # Outer corner; inky wedges interrupted by negative spaces and individual cilia.
    p.fill('367 575 C316 539 260 532 191 470 Q276 507 373 468 L421 492 L387 555 L448 647 '
           'Q396 607 357 590 Q317 573 284 539 Q350 564 367 575','291327')
    p.fill('370 435 C327 428 259 369 246 296 Q306 384 415 373 L484 344 L395 471',lash)
    p.fill('409 391 Q337 356 292 245 Q379 347 493 315 L493 355 L449 396', lash)
    p.fill('461 331 Q377 281 363 169 C409 274 470 270 539 264 L481 342', lash)
    p.fill('499 298 Q435 251 434 178 Q474 267 597 241 L540 288',lash)
    p.fill('583 253 Q518 220 527 153 Q551 220 646 224 L610 254',lash)
    p.fill('670 229 Q597 211 599 135 Q621 202 737 203',lash)
    p.fill('714 218 Q665 205 657 153 Q697 200 773 197', lash)
    p.fill('775 224 Q739 189 738 138 Q767 194 840 208', lash)
    p.fill('845 215 Q815 185 815 142 Q850 202 908 204', lash)
    for s,w in [('402 509 Q282 517 175 398',14), ('400 454 Q318 458 224 371',10),
                ('347 403 Q254 354 227 297',6),('436 377 Q300 325 279 212',7),
                ('466 314 Q397 285 343 180',9), ('371 328 Q294 269 294 192',4),
                ('481 325 Q440 277 417 197',12), ('553 258 Q482 227 472 169',9),
                ('630 231 Q598 219 553 158',9),('663 234 Q556 169 570 104',6),
                ('697 225 Q636 202 624 142',8),('790 210 Q726 199 710 139',7),
                ('814 194 Q791 178 772 133',4), ('870 205 Q844 181 851 137',6),
                ('960 236 Q921 185 946 146',10), ('971 225 Q946 207 966 166',6),
                ('980 232 Q930 203 915 145',8), ('1037 247 Q1005 223 1032 159',8),
                ('1068 260 Q1042 225 1073 191',10), ('1163 309 Q1120 270 1156 239',8),
                ('1200 329 Q1171 297 1200 267',7), ('1257 374 Q1221 331 1249 308',6)]:
        p.line(s,[1.3*w,w,.38*w,0],'321729')
    p.line('430 449 Q742 -74 1349 452',[0,25,12,0],'35192d',.85)
    # Copper and indigo reflected in each soot-coloured stroke.
    p.fill('299 451 Q363 484 420 396 C530 251 667 206 753 208 '
           'C536 241 488 443 363 507 Q334 480 299 451','6b3340',.82)
    p.fill('410 390 Q384 380 332 338 L393 362 L513 312 L448 370','643345',.95)
    p.fill('447 359 Q513 259 632 241 Q602 248 589 280 L568 268 L526 320 L528 295','945763',.75)
    p.fill('499 311 L547 284 L543 266 L573 258 L575 248 L611 241 Q556 280 537 300','f3a576',.82)
    p.fill('943 229 Q1086 232 1330 438 Q1157 292 976 248','6c3945')
    p.line('1022 256 C1121 287 1305 375 1414 522',[1,5,2,0],'a74f40')
    p.line('302 442 Q414 477 578 267',[0,4,2,0],'ea8d62')
    p.line('234 492 Q319 544 382 523',[0,4,1],'ae5c53')
    p.line('319 293 Q379 348 467 341',[0,5,0],'be7756')
    p.line('391 245 Q431 282 462 282',[0,4,0],'b87562')
    p.line('579 256 Q651 219 803 210', [0,5,0], 'ad5f64')
    p.line('817 198 Q899 196 973 222',[0,4,1],'974c53')
    p.line(at_lid(364,1350,True,2),[23,21,13,11,8,8,9,10,6,1], '160f25')
    for x, l in [(452,35),(483,27),(493,46),(550,53),(582,34),(607,44),(701,24),
                 (743,14),(789,26),(896,17),(939,20),(984,11),(1108,14)]:
        y = lids(x)[0]
        p.line(bezier((x-18,y-6),(x-3,y+4),(x+.24*l,y+.54*l),(x+l*.7,y+l*.5)),
               [7,8,4,0], '201024',.93)
    p.line('1430 518 C1494 587 1532 667 1576 711',[0,12,7,1], '99453e')
    return p.finish()


def glint(p,x,y,w,h,angle,c='fffade',alpha=1.):
    u, v = np.cos(angle), np.sin(angle)
    rx, ry = np.array([u,v])*w, np.array([-v,u])*h
    o = np.array([x,y])
    pts = []
    for a,b in [(rx,ry),(ry,-rx),(-rx,-ry),(-ry,rx)]:
        pts.extend(bezier(o+a, o+a*.095, o+b*.14, o+b,16))
    p.stamp(pts,c,alpha,.5)


CX, CY, RX, RY = 961, 492, 340, 373


def arc(deg1,deg2,rad):
    theta = np.linspace(deg1,deg2,160)*np.pi/180
    return np.stack([CX+np.cos(theta)*RX*rad,CY+np.sin(theta)*RY*rad],axis=-1)


def crystal():
    x, y = (X-CX)/RX, (Y-CY)/RY
    d = np.hypot(x,y)
    theta = np.arctan2(y,x)
    rng = np.random.default_rng(1091)
    sclera = ramp(Y+.13*(1043-X), (200,'a495ad'), (401,'dccee0'), (534,'fff7ee'),
                  (747,'fffdf7'), (952,'ffe4d9'))
    sclera = glow(sclera,367,519,198,179,'af5f73',.89)
    sclera = glow(sclera,1543,681,139,115,'ea8a78',.85)
    sclera = glow(sclera,513,748,210,98,'f9a693',.26)
    sclera = glow(sclera,586,500,181,145,'f7beaf',.85)
    sclera = mix(sclera,'a66a85',np.exp(-np.abs(d-1.01)*47)*.49)
    # Sumi border, vitreous indigo above, topaz in the transmitted light below.
    iris = ramp(y+.11*x,(-1,'131025'),(-.36,'242039'),(-.12,'5d3043'), (.12,'b55832'),
                (.34,'ef8d38'), (.53,'ffcb54'), (.76,'ffcb70'), (1,'e45027'))
    iris = mix(iris,'571725',smooth(.65,.96,d)*.67)
    iris = mix(iris,'1b0f27',smooth(.89,.96,d))
    iris = mix(iris,'55304b',smooth(.968,1.,d)*.82)
    iris = mix(iris,'d13819',np.exp(-((d-.882)**2)/.00052)*sat(y+.5)*.79)
    # Soft radial brush marks follow the bow of the cornea.
    tk = theta+.023*np.sin(theta*6+d*5)-d*.024
    spokes = np.zeros_like(d)
    for samples,weight in [(55,.58),(176,.34),(462,.18),(910,.08)]:
        row = rng.standard_normal(samples)
        row[-1]=row[0]
        spokes += weight*np.interp((tk/np.pi*.5+.5)%1,np.linspace(0,1,samples), row).astype('f')
    spokes *= smooth(.25,.56,d)*smooth(.91,.79,d)*smooth(-.52,.4,y)
    iris += spokes[...,None]*np.array([33,33,26],'f')
    sunflower = .453+.024*np.sin(9*theta)-.013*np.cos(17*theta)+.042*spokes
    iris = mix(iris,'9f2416', .52*np.exp(-np.abs((d-sunflower)*28))*sat(y+.53))
    iris = mix(iris,'ffcd74', .75*np.exp(-np.abs((d-sunflower-.051)*40))*sat(.65-x))
    pd = np.hypot((x-.003)/.336,(y+.01)/.476)
    dark = ramp(y+.13*x,(-.4,'0b0c1c'),(.13,'1a1024'),(.29,'45162a'),(.42,'cb491b'))
    iris = mix(iris,'da421f',np.exp(-np.abs((pd-1.007)*13))*.68)
    iris = mix(iris,dark,smooth(1.015,.982,pd))
    iris = mix(iris,'fff697',np.exp(-np.abs(pd-1.)*58)*smooth(.1,.4,y))
    iris = glow(iris,1006,722,160,133,'fff078',.88)
    iris = glow(iris,789,453,152,109,'427dbc',.5)
    iris = glow(iris,1160,397,141,160,'983b6e',.35)
    iris = glow(iris,703,614,59,69,'ff813a',.68)
    # Reflect our own cloud plate as an actual curved horizon, no external photos.
    sky = np.asarray(Image.open(OUT/'DawnMorning.png').convert('RGB'),'f')
    a = np.clip((x+.9)*1024,0,W-1).astype('i')
    b = np.clip((y-.319+.26*x**2+.1*x)*1520+450,0,H-1).astype('i')
    sr = sky[b,a]
    tint = sr * np.array([1.14,.76,.39],'f')
    iris = mix(iris,tint,smooth(.22,.43,y+.16*x*x+.1*x)*smooth(.87,.69,d)*.68)
    return bitmap(mix(sclera,iris,smooth(1.006,.994,d)))


def iris_paint():
    p = Paint(crystal())
    rng = np.random.default_rng(513)
    # Ragged limbal ring. A few split fibres catch the light; the others stay quiet.
    for i in range(336):
        a = rng.uniform(-.25,3.44)
        c = rng.choice(['f9842d','a73f32','fcc14c','ffc655','4e1b29','fff4a8'])
        r1, r2 = rng.uniform(.54,.849), rng.uniform(.857,.943)
        q = np.array([CX,CY])
        def point(rad,t):
            return q+[RX*rad*np.cos(t), RY*rad*np.sin(t)]
        r = (r1+r2)*.5
        pts = bezier(point(r1,a),point(r,a-.022),point(r,a+.006),point(r2,a+.017),12)
        p.line(pts,[0, rng.uniform(.7,5.2), rng.uniform(.4,3),0], c, rng.uniform(.22,.72))
    p.line(arc(36,155,.89), [0,8,3,5,0], 'f57227')
    p.line(arc(78,174,.936), [0,3,2,0], 'ffa243')
    p.line(arc(-22,71,.968), [0,3,2,0], 'ffb854')
    p.line(arc(146,210,.91), [0,8,0], 'a45543', .85)
    p.line(arc(47,113,.805), [0,10,3,0], 'ffe563',.92)
    p.line(arc(46,68,.828), [0,2,0], 'ffffc2')
    p.line(arc(91,143,.749), [0,11,9,0], 'ffee8f',.97)
    p.line(arc(28,76,.62), [0,4,4,0], 'ffb139')
    # Upper iris mirrors the edges of the fringe.
    p.fill('631 451 Q717 259 885 289 Q772 322 736 431 Q751 374 775 344 '
           'Q714 402 701 483 L710 399 L666 487 L681 422','172147', .88)
    p.fill('718 367 Q825 284 930 296 L862 372 L870 342 L785 427 L794 383 L736 469', '0c1a3a',.69)
    p.fill('991 296 Q1137 333 1195 429 Q1176 423 1151 432 L1128 391 L1126 412 '
           'L1082 371 L1080 433 L1053 363 L1057 392', '1c1231',.74)
    p.fill('666 480 Q767 381 853 413 L789 438 L803 448 Q763 434 666 480','5bbde2', .81)
    p.line('685 460 Q796 376 881 438',[0,3,0],'9aeaff')
    # Crescent of blue sky opposed to the peach reflected sunrise.
    p.line(arc(134,217,.87),[0,34,33,21,0], '2ee4fd',.57,21)
    p.line(arc(139,207,.848),[0,15,17,8,0], '47d2f4',.89)
    p.line(arc(147,204,.85),[0,6,2,2,0], 'e6ffff')
    p.line(arc(124,168,.827),[0,4,0],'48faef')
    p.fill('648 520 Q662 584 698 641 Q688 619 686 578 L710 626 Q685 546 680 421 '
           'L668 502 L665 476', '90ffff',.8)
    p.fill('714 562 Q733 611 794 654 L776 626 L817 648 Q766 626 733 572 L739 603', '8ffffc', .94)
    p.line('1229 436 C1291 635 1165 758 1100 773',[0,4,3,0], 'ffeb88')
    p.line('1251 481 C1262 561 1244 600 1225 647',[0,9,0], 'fff4a0',.9)
    # Bright hair-thin horizon and curling clouds underneath.
    p.line('694 603 Q937 672 1257 528',[0,5,3,0],'ffcf50',.92)
    p.line('828 625 Q1023 654 1206 558',[0,4,2,0], 'fffcbb')
    p.fill('723 678 Q762 664 783 683 L789 680 Q812 668 851 690 Q812 683 789 690 '
           'L847 707 L790 691 Q748 693 723 678', 'fff39b',.8)
    p.fill('1133 632 Q1144 612 1174 610 Q1189 595 1215 603 Q1225 591 1251 591 '
           'Q1214 594 1216 610 Q1185 607 1175 621 Q1148 620 1133 632','fff6af',.95)
    p.dot(1060,625,118,79,'ffad2f',.9,47)
    p.dot(1060,623,83,51,'fff994',.9,29)
    p.dot(1058,623,29,27,'fffbd4',1,5)
    p.dot(1058,623,20,21,'ffffef')
    p.line('907 638 Q1053 631 1189 598',[0,5,0],'ffffe2',.95,.7)
    # Pools of light under the pupil, small floating motes.
    p.fill('795 731 Q858 778 945 758 L933 779 L989 757 L984 766 L1095 728 '
           'Q1044 789 896 789 L916 779 Q842 778 795 731', 'fffaa0',.84)
    p.line('826 763 Q986 829 1139 692', [0,4,1,0], 'fffcbd')
    p.line('872 777 Q940 791 1034 766',[0,10,0],'fffbbc')
    for _ in range(139):
        a = rng.uniform(-.35,3.7)
        r = rng.uniform(.42,.92)
        x, y = CX+RX*np.cos(a)*r,CY+RY*np.sin(a)*r
        size = .43+3.8*rng.random()**2
        color = rng.choice(['ffe9ae','fff295','ffffff','ff9540','fff54a'])
        if size>2.8:
            p.dot(x,y,size*1.9,size*1.9,'fff163',.76,size*1.75)
        p.dot(x,y,size,size*.91,color, rng.uniform(.44,1),.47)
    # White reflections are asymmetrical, never a pair of perfect circles.
    p.dot(765,398,86,68,'85c7ff',.9,44)
    p.fill('710 456 Q676 438 702 380 C729 333 797 340 822 371 L796 404 '
           'Q779 439 744 440 L756 432 Q725 440 710 456', 'ddfaff',.99,1.5)
    p.fill('706 431 Q685 383 746 359 Q781 355 799 373 L781 384 L779 402 '
           'Q742 410 721 433 L730 414', 'fffef9',1,.8)
    p.fill('773 447 Q791 416 844 400 Q816 444 773 447','ffffff',.94)
    p.dot(854,373,13,8,'ffffff',.98,1)
    p.dot(699,489,9,14,'c4ffff',.95,1.2)
    p.dot(912,450,8,7,'fffde9',.97,1.2)
    p.dot(1182,509,28,23,'ffbe65',.97,16)
    p.fill('1158 525 Q1153 487 1207 485 Q1204 512 1158 525', 'fffecf',1,.9)
    p.dot(1206,521,6,8,'ffffff',.96,.9)
    p.dot(1184,693,22,11,'ffe89a',.85,4)
    p.fill('1155 711 Q1174 680 1208 684 Q1185 705 1155 711','fffcec',.99,.8)
    p.dot(1118,734,6,5,'ffffd9')
    p.dot(788,757,9,6,'fffddb')
    p.dot(800,771,5,4,'fff9c5')
    for x,y,w,h,a in [(811,405,50,72,-.22),(729,622,23,41,-.21),(883,705,13,24,.1),
                      (1185,683,25,38,-.21),(1223,438,18,29,-.23),(1074,580,13,24,-.26)]:
        glint(p,x,y,w,h,a)
    return p.finish()

if __name__ == '__main__':
    save('Face', skin())
    save('Iris', iris_paint())
    save('Lid', lashes())
