using System;
using UnityEngine;

namespace Sinterweld.Core
{
    // IEEE-754 float64 4x4 matrix helper to avoid float32 cancellation when composing
    // and inverting transform chains for small/scaled parts and decal projections.
    internal readonly struct DoubleMatrix4x4
    {
        public readonly double M00, M01, M02, M03;
        public readonly double M10, M11, M12, M13;
        public readonly double M20, M21, M22, M23;
        public readonly double M30, M31, M32, M33;

        public DoubleMatrix4x4(
            double m00, double m01, double m02, double m03,
            double m10, double m11, double m12, double m13,
            double m20, double m21, double m22, double m23,
            double m30, double m31, double m32, double m33
        )
        {
            M00 = m00; M01 = m01; M02 = m02; M03 = m03;
            M10 = m10; M11 = m11; M12 = m12; M13 = m13;
            M20 = m20; M21 = m21; M22 = m22; M23 = m23;
            M30 = m30; M31 = m31; M32 = m32; M33 = m33;
        }

        public static DoubleMatrix4x4 FromMatrix4x4(Matrix4x4 m)
        {
            return new DoubleMatrix4x4(
                m.m00, m.m01, m.m02, m.m03,
                m.m10, m.m11, m.m12, m.m13,
                m.m20, m.m21, m.m22, m.m23,
                m.m30, m.m31, m.m32, m.m33
            );
        }

        public static DoubleMatrix4x4 Translate(double tx, double ty, double tz)
        {
            return new DoubleMatrix4x4(
                1.0, 0.0, 0.0, tx,
                0.0, 1.0, 0.0, ty,
                0.0, 0.0, 1.0, tz,
                0.0, 0.0, 0.0, 1.0
            );
        }

        public static DoubleMatrix4x4 RotateFromQuaternion(Quaternion q)
        {
            double qx = q.x, qy = q.y, qz = q.z, qw = q.w;
            double norm = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            if (norm > 1e-12)
            {
                qx /= norm; qy /= norm; qz /= norm; qw /= norm;
            }

            double x2 = qx + qx, y2 = qy + qy, z2 = qz + qz;
            double xx = qx * x2, yy = qy * y2, zz = qz * z2;
            double xy = qx * y2, xz = qx * z2, yz = qy * z2;
            double wx = qw * x2, wy = qw * y2, wz = qw * z2;

            return new DoubleMatrix4x4(
                1.0 - (yy + zz), xy - wz, xz + wy, 0.0,
                xy + wz, 1.0 - (xx + zz), yz - wx, 0.0,
                xz - wy, yz + wx, 1.0 - (xx + yy), 0.0,
                0.0, 0.0, 0.0, 1.0
            );
        }

        // Builds world-to-weldModel transform from world origin and already-inverted weld rotation.
        public static DoubleMatrix4x4 WorldToWeldModel(Vector3 weldOriginWorldPos, Quaternion invWeldRot)
        {
            DoubleMatrix4x4 r = RotateFromQuaternion(invWeldRot);
            DoubleMatrix4x4 t = Translate(-weldOriginWorldPos.x, -weldOriginWorldPos.y, -weldOriginWorldPos.z);
            return Multiply(r, t);
        }

        public Matrix4x4 ToMatrix4x4()
        {
            return new Matrix4x4
            {
                m00 = (float)M00, m01 = (float)M01, m02 = (float)M02, m03 = (float)M03,
                m10 = (float)M10, m11 = (float)M11, m12 = (float)M12, m13 = (float)M13,
                m20 = (float)M20, m21 = (float)M21, m22 = (float)M22, m23 = (float)M23,
                m30 = (float)M30, m31 = (float)M31, m32 = (float)M32, m33 = (float)M33,
            };
        }

        public double Determinant3x3()
        {
            return M00 * (M11 * M22 - M12 * M21)
                - M01 * (M10 * M22 - M12 * M20)
                + M02 * (M10 * M21 - M11 * M20);
        }

        public bool TryInvertAffine(out DoubleMatrix4x4 inv)
        {
            double c00 = M11 * M22 - M12 * M21;
            double c01 = M12 * M20 - M10 * M22;
            double c02 = M10 * M21 - M11 * M20;
            double det = M00 * c00 + M01 * c01 + M02 * c02;
            if (Math.Abs(det) <= 1e-24 || double.IsNaN(det) || double.IsInfinity(det))
            {
                inv = default;
                return false;
            }

            double invDet = 1.0 / det;
            double i00 = c00 * invDet;
            double i01 = (M02 * M21 - M01 * M22) * invDet;
            double i02 = (M01 * M12 - M02 * M11) * invDet;

            double i10 = c01 * invDet;
            double i11 = (M00 * M22 - M02 * M20) * invDet;
            double i12 = (M02 * M10 - M00 * M12) * invDet;

            double i20 = c02 * invDet;
            double i21 = (M01 * M20 - M00 * M21) * invDet;
            double i22 = (M00 * M11 - M01 * M10) * invDet;

            double i03 = -(i00 * M03 + i01 * M13 + i02 * M23);
            double i13 = -(i10 * M03 + i11 * M13 + i12 * M23);
            double i23 = -(i20 * M03 + i21 * M13 + i22 * M23);

            inv = new DoubleMatrix4x4(
                i00, i01, i02, i03,
                i10, i11, i12, i13,
                i20, i21, i22, i23,
                0.0, 0.0, 0.0, 1.0
            );
            return true;
        }

        public DoubleMatrix4x4 Transpose3x3()
        {
            return new DoubleMatrix4x4(
                M00, M10, M20, 0.0,
                M01, M11, M21, 0.0,
                M02, M12, M22, 0.0,
                0.0, 0.0, 0.0, 1.0
            );
        }

        public static DoubleMatrix4x4 Multiply(DoubleMatrix4x4 a, DoubleMatrix4x4 b)
        {
            return new DoubleMatrix4x4(
                a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20 + a.M03 * b.M30,
                a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21 + a.M03 * b.M31,
                a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22 + a.M03 * b.M32,
                a.M00 * b.M03 + a.M01 * b.M13 + a.M02 * b.M23 + a.M03 * b.M33,

                a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20 + a.M13 * b.M30,
                a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
                a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
                a.M10 * b.M03 + a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,

                a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20 + a.M23 * b.M30,
                a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
                a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
                a.M20 * b.M03 + a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,

                a.M30 * b.M00 + a.M31 * b.M10 + a.M32 * b.M20 + a.M33 * b.M30,
                a.M30 * b.M01 + a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
                a.M30 * b.M02 + a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
                a.M30 * b.M03 + a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33
            );
        }

        public Vector3 MultiplyPoint3x4(Vector3 p)
        {
            double x = M00 * p.x + M01 * p.y + M02 * p.z + M03;
            double y = M10 * p.x + M11 * p.y + M12 * p.z + M13;
            double z = M20 * p.x + M21 * p.y + M22 * p.z + M23;
            return new Vector3((float)x, (float)y, (float)z);
        }

        public void MultiplyPoint3x4(Vector3 p, out double ox, out double oy, out double oz)
        {
            ox = M00 * p.x + M01 * p.y + M02 * p.z + M03;
            oy = M10 * p.x + M11 * p.y + M12 * p.z + M13;
            oz = M20 * p.x + M21 * p.y + M22 * p.z + M23;
        }

        public Vector3 MultiplyVectorNormalized(Vector3 v, Vector3 fallback)
        {
            double x = M00 * v.x + M01 * v.y + M02 * v.z;
            double y = M10 * v.x + M11 * v.y + M12 * v.z;
            double z = M20 * v.x + M21 * v.y + M22 * v.z;
            double lenSq = x * x + y * y + z * z;
            if (lenSq <= 1e-24 || double.IsNaN(lenSq) || double.IsInfinity(lenSq))
                return fallback;
            double invLen = 1.0 / Math.Sqrt(lenSq);
            return new Vector3((float)(x * invLen), (float)(y * invLen), (float)(z * invLen));
        }

        // Extracts exact (pos, rot, scale) if the 3x3 linear block is orthogonal (no shear).
        public bool TryDecomposeOrthogonalTRS(
            out Vector3 position,
            out Quaternion rotation,
            out Vector3 scale
        )
        {
            position = new Vector3((float)M03, (float)M13, (float)M23);

            double sx = Math.Sqrt(M00 * M00 + M10 * M10 + M20 * M20);
            double sy = Math.Sqrt(M01 * M01 + M11 * M11 + M21 * M21);
            double sz = Math.Sqrt(M02 * M02 + M12 * M12 + M22 * M22);

            if (sx <= 1e-12 || sy <= 1e-12 || sz <= 1e-12)
            {
                rotation = Quaternion.identity;
                scale = Vector3.one;
                return false;
            }

            double ux0 = M00 / sx, ux1 = M10 / sx, ux2 = M20 / sx;
            double uy0 = M01 / sy, uy1 = M11 / sy, uy2 = M21 / sy;
            double uz0 = M02 / sz, uz1 = M12 / sz, uz2 = M22 / sz;

            double dotXY = Math.Abs(ux0 * uy0 + ux1 * uy1 + ux2 * uy2);
            double dotXZ = Math.Abs(ux0 * uz0 + ux1 * uz1 + ux2 * uz2);
            double dotYZ = Math.Abs(uy0 * uz0 + uy1 * uz1 + uy2 * uz2);
            if (dotXY > 1e-3 || dotXZ > 1e-3 || dotYZ > 1e-3)
            {
                rotation = Quaternion.identity;
                scale = Vector3.one;
                return false;
            }

            if (Determinant3x3() < 0.0)
            {
                sx = -sx;
                ux0 = -ux0;
                ux1 = -ux1;
                ux2 = -ux2;
            }

            rotation = RotationMatrixToQuaternion(
                ux0, uy0, uz0,
                ux1, uy1, uz1,
                ux2, uy2, uz2
            );
            scale = new Vector3((float)sx, (float)sy, (float)sz);
            return true;
        }

        private static Quaternion RotationMatrixToQuaternion(
            double r00, double r01, double r02,
            double r10, double r11, double r12,
            double r20, double r21, double r22
        )
        {
            double trace = r00 + r11 + r22;
            double w, x, y, z;
            if (trace > 0.0)
            {
                double s = Math.Sqrt(trace + 1.0) * 2.0;
                w = 0.25 * s;
                x = (r21 - r12) / s;
                y = (r02 - r20) / s;
                z = (r10 - r01) / s;
            }
            else if (r00 > r11 && r00 > r22)
            {
                double s = Math.Sqrt(1.0 + r00 - r11 - r22) * 2.0;
                w = (r21 - r12) / s;
                x = 0.25 * s;
                y = (r01 + r10) / s;
                z = (r02 + r20) / s;
            }
            else if (r11 > r22)
            {
                double s = Math.Sqrt(1.0 + r11 - r00 - r22) * 2.0;
                w = (r02 - r20) / s;
                x = (r01 + r10) / s;
                y = 0.25 * s;
                z = (r12 + r21) / s;
            }
            else
            {
                double s = Math.Sqrt(1.0 + r22 - r00 - r11) * 2.0;
                w = (r10 - r01) / s;
                x = (r02 + r20) / s;
                y = (r12 + r21) / s;
                z = 0.25 * s;
            }

            double len = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (len <= 1e-12)
                return Quaternion.identity;
            return new Quaternion((float)(x / len), (float)(y / len), (float)(z / len), (float)(w / len));
        }
    }
}
