using System;

namespace CadGit.AutoCAD.Mapping
{
    /// <summary>
    /// Phép đặt của khối chèn (spec/format.md §6.1):
    /// `position + A(normal) · Rz(rotation) · diag(scale) · (p − base)`.
    /// Ma trận 4×4 xếp theo hàng, như `Matrix3d` của AutoCAD.
    /// </summary>
    public static class BlockPlacement
    {
        public static double[] Matrix(AcadBlockReference d)
        {
            var ax = OcsTransform.ToWcs(1.0, 0.0, 0.0, d.Nx, d.Ny, d.Nz);
            var ay = OcsTransform.ToWcs(0.0, 1.0, 0.0, d.Nx, d.Ny, d.Nz);
            var n = OcsTransform.ToWcs(0.0, 0.0, 1.0, d.Nx, d.Ny, d.Nz);
            double cos = Math.Cos(d.Rotation), sin = Math.Sin(d.Rotation);
            double[] Row(double axisX, double axisY, double normal, double position)
            {
                double x = d.Sx * (cos * axisX + sin * axisY);
                double y = d.Sy * (cos * axisY - sin * axisX);
                double z = d.Sz * normal;
                return new[] { x, y, z, position - (x * d.Bx + y * d.By + z * d.Bz) };
            }
            var m = new double[16];
            Row(ax.X, ay.X, n.X, d.X).CopyTo(m, 0);
            Row(ax.Y, ay.Y, n.Y, d.Y).CopyTo(m, 4);
            Row(ax.Z, ay.Z, n.Z, d.Z).CopyTo(m, 8);
            m[15] = 1.0;
            return m;
        }

        /// <summary>Độ lệch tương đối cho phép ở phần xoay và tỉ lệ (bằng một bậc lượng tử của góc và tỉ lệ).</summary>
        private const double LinearTolerance = 1e-9;

        /// <summary>Độ lệch cho phép ở phần dời, tính bằng đơn vị bản vẽ (bằng một bậc lượng tử của tọa độ).</summary>
        private const double OffsetTolerance = 1e-6;

        /// <summary>
        /// Phép biến đổi thật của bản vẽ có đúng công thức trên không. Phần dời chứa tích của phần xoay với
        /// `base`, nên sai số cho phép lớn dần theo độ lớn của tọa độ.
        /// </summary>
        public static bool Matches(AcadBlockReference d, double[] actual)
        {
            var expected = Matrix(d);
            double scale = Math.Max(Math.Abs(d.Sx), Math.Max(Math.Abs(d.Sy), Math.Abs(d.Sz)));
            double reach = Math.Abs(d.X) + Math.Abs(d.Y) + Math.Abs(d.Z)
                + scale * (Math.Abs(d.Bx) + Math.Abs(d.By) + Math.Abs(d.Bz));
            for (int i = 0; i < 16; i++)
            {
                double allowed = i % 4 == 3 ? OffsetTolerance + LinearTolerance * reach : LinearTolerance * Math.Max(1.0, scale);
                if (!(Math.Abs(actual[i] - expected[i]) <= allowed)) return false;
            }
            return true;
        }
    }
}
